#nullable enable
using System;

namespace CustomTouchpad;

public readonly record struct DtwAlignmentResult(
    float MeanCost,
    float TailCostP90,
    float MaxPosError,
    float OptimalAngleRad);

/// <summary>
/// İki adımlı kısıtlı Procrustes açı hizalaması + Sakoe-Chiba bantlı çok-kanallı DTW eşleştiricisi.
/// Konum, birim teğet ve işaretli ince eğrilik üzerinden hizalama yapar; kuyruk sapmasını (P90) korur.
/// </summary>
public static class GestureDtw
{
    public const float MaxRotationRad = 22f * MathF.PI / 180f;
    public const int SakoeChibaRadius = 10;
    private const float OffDiagonalPenalty = 1.04f;
    private const float Inf = 1e9f;

    public static float ComputeBoundedProcrustesAngle(
        GestureDescriptor query,
        GestureDescriptor template,
        float maxAngleRad = MaxRotationRad)
    {
        float num = 0f, den = 0f;
        for (int i = 0; i < GestureDescriptor.NumPoints; i++)
        {
            float qx = query.X[i], qy = query.Y[i];
            float tx = template.X[i], ty = template.Y[i];
            num += qx * ty - qy * tx;
            den += qx * tx + qy * ty;
        }
        float theta = MathF.Atan2(num, den);
        return Math.Clamp(theta, -maxAngleRad, maxAngleRad);
    }

    public static DtwAlignmentResult Align(
        GestureDescriptor query,
        GestureDescriptor template,
        bool refineAngle = false,
        float maxAngleRad = MaxRotationRad)
    {
        if (query.StrokeCount != template.StrokeCount)
            return new DtwAlignmentResult(Inf, Inf, Inf, 0f);

        float theta = ComputeBoundedProcrustesAngle(query, template, maxAngleRad);
        var aligned = RunBandedDtw(query, template, theta, out var pairsQ, out var pairsT, out int pairCount);

        if (refineAngle && pairCount >= 8)
        {
            float num = 0f, den = 0f;
            for (int k = 0; k < pairCount; k++)
            {
                int qi = pairsQ[k];
                int ti = pairsT[k];
                float qx = query.X[qi], qy = query.Y[qi];
                float tx = template.X[ti], ty = template.Y[ti];
                num += qx * ty - qy * tx;
                den += qx * tx + qy * ty;
            }
            float refined = Math.Clamp(MathF.Atan2(num, den), -maxAngleRad, maxAngleRad);
            if (MathF.Abs(refined - theta) > 0.015f)
            {
                theta = refined;
                aligned = RunBandedDtw(query, template, theta, out _, out _, out _);
            }
        }

        return aligned;
    }

    private static DtwAlignmentResult RunBandedDtw(
        GestureDescriptor query,
        GestureDescriptor template,
        float angleRad,
        out int[] outQ,
        out int[] outT,
        out int outCount)
    {
        float cos = MathF.Cos(angleRad);
        float sin = MathF.Sin(angleRad);

        Span<float> qx = stackalloc float[GestureDescriptor.NumPoints];
        Span<float> qy = stackalloc float[GestureDescriptor.NumPoints];
        Span<float> qtx = stackalloc float[GestureDescriptor.NumPoints];
        Span<float> qty = stackalloc float[GestureDescriptor.NumPoints];

        for (int i = 0; i < GestureDescriptor.NumPoints; i++)
        {
            qx[i] = query.X[i] * cos - query.Y[i] * sin;
            qy[i] = query.X[i] * sin + query.Y[i] * cos;
            qtx[i] = query.Tx[i] * cos - query.Ty[i] * sin;
            qty[i] = query.Tx[i] * sin + query.Ty[i] * cos;
        }

        // En fazla 2*NumPoints uzunluğunda adım birikimi
        outQ = new int[GestureDescriptor.NumPoints * 2];
        outT = new int[GestureDescriptor.NumPoints * 2];
        Span<float> stepCosts = stackalloc float[GestureDescriptor.NumPoints * 2];
        Span<float> posErrors = stackalloc float[GestureDescriptor.NumPoints * 2];
        Span<int> revQ = stackalloc int[GestureDescriptor.NumPoints * 2];
        Span<int> revT = stackalloc int[GestureDescriptor.NumPoints * 2];
        int totalSteps = 0;
        double sumCost = 0;
        float maxPosError = 0f;

        for (int s = 0; s < query.StrokeCount; s++)
        {
            (int qStart, int n) = query.Strokes[s];
            (int tStart, int m) = template.Strokes[s];
            int band = Math.Clamp(Math.Max(n, m) / 3 + Math.Abs(n - m), 6, SakoeChibaRadius + Math.Abs(n - m) + 2);

            float[,] dp = new float[n, m];
            byte[,] dir = new byte[n, m]; // 1: diag, 2: down (i-1), 3: right (j-1)

            for (int i = 0; i < n; i++)
                for (int j = 0; j < m; j++)
                    dp[i, j] = Inf;

            for (int i = 0; i < n; i++)
            {
                int centerJ = n > 1 ? (int)MathF.Round((float)i * (m - 1) / (n - 1)) : 0;
                int jMin = Math.Max(0, centerJ - band);
                int jMax = Math.Min(m - 1, centerJ + band);

                for (int j = jMin; j <= jMax; j++)
                {
                    int qi = qStart + i;
                    int ti = tStart + j;

                    float dx = qx[qi] - template.X[ti];
                    float dy = qy[qi] - template.Y[ti];
                    float posSq = dx * dx + dy * dy;
                    float tangentDot = qtx[qi] * template.Tx[ti] + qty[qi] * template.Ty[ti];
                    float dk = query.Kappa[qi] - template.Kappa[ti];
                    float c = 1.0f * posSq + 0.85f * (1f - tangentDot) + 0.55f * (dk * dk);

                    if (i == 0 && j == 0)
                    {
                        dp[0, 0] = c;
                        dir[0, 0] = 1;
                    }
                    else
                    {
                        float best = Inf;
                        byte bestDir = 1;

                        if (i > 0 && j > 0 && dp[i - 1, j - 1] < best)
                        {
                            best = dp[i - 1, j - 1];
                            bestDir = 1;
                        }
                        if (i > 0)
                        {
                            float cand = dp[i - 1, j];
                            if (cand < best)
                            {
                                best = cand;
                                bestDir = 2;
                            }
                        }
                        if (j > 0)
                        {
                            float cand = dp[i, j - 1];
                            if (cand < best)
                            {
                                best = cand;
                                bestDir = 3;
                            }
                        }

                        float stretch = bestDir == 1 ? 1.0f : OffDiagonalPenalty;
                        dp[i, j] = best + c * stretch;
                        dir[i, j] = bestDir;
                    }
                }
            }

            if (!float.IsFinite(dp[n - 1, m - 1]) || dp[n - 1, m - 1] >= Inf * 0.5f)
            {
                outCount = 0;
                return new DtwAlignmentResult(Inf, Inf, Inf, angleRad);
            }

            // Geri izleme (geri sırada geçici diziye alıp düz sıraya çeviriyoruz)
            int len = 0;
            int ci = n - 1, cj = m - 1;
            while (ci > 0 || cj > 0)
            {
                revQ[len] = qStart + ci;
                revT[len] = tStart + cj;
                len++;
                byte d = dir[ci, cj];
                if (d == 1) { ci--; cj--; }
                else if (d == 2) { ci--; }
                else { cj--; }
            }
            revQ[len] = qStart;
            revT[len] = tStart;
            len++;

            for (int k = len - 1; k >= 0; k--)
            {
                int qi = revQ[k];
                int ti = revT[k];
                float dx = qx[qi] - template.X[ti];
                float dy = qy[qi] - template.Y[ti];
                float posSq = dx * dx + dy * dy;
                float posDist = MathF.Sqrt(posSq);
                float tangentDot = qtx[qi] * template.Tx[ti] + qty[qi] * template.Ty[ti];
                float dk = query.Kappa[qi] - template.Kappa[ti];
                float c = 1.0f * posSq + 0.85f * (1f - tangentDot) + 0.55f * (dk * dk);

                outQ[totalSteps] = qi;
                outT[totalSteps] = ti;
                stepCosts[totalSteps] = c;
                posErrors[totalSteps] = posDist;
                sumCost += c;
                if (posDist > maxPosError) maxPosError = posDist;
                totalSteps++;
            }
        }

        // Çok çizgili jestlerde çizgiler arası kalem-yukarı atlama vektör cezası
        float jumpPenalty = 0f;
        if (query.JumpX.Length > 0)
        {
            float sumJump = 0f;
            for (int k = 0; k < query.JumpX.Length; k++)
            {
                float rjx = query.JumpX[k] * cos - query.JumpY[k] * sin;
                float rjy = query.JumpX[k] * sin + query.JumpY[k] * cos;
                float jdx = rjx - template.JumpX[k];
                float jdy = rjy - template.JumpY[k];
                sumJump += jdx * jdx + jdy * jdy;
            }
            jumpPenalty = 0.80f * (sumJump / query.JumpX.Length);
        }

        float meanCost = (float)(sumCost / Math.Max(1, totalSteps)) + jumpPenalty;
        float tailCost = Percentile90(stepCosts[..totalSteps]) + jumpPenalty;
        outCount = totalSteps;
        return new DtwAlignmentResult(meanCost, tailCost, maxPosError, angleRad);
    }

    private static float Percentile90(Span<float> values)
    {
        if (values.Length == 0) return Inf;
        values.Sort();
        int idx = Math.Clamp((int)MathF.Floor(0.90f * (values.Length - 1)), 0, values.Length - 1);
        return values[idx];
    }
}
