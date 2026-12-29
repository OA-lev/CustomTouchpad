#nullable enable
using System;

namespace CustomTouchpad;

/// <summary>
/// 32x32x8 boyutlu 3D Yönelimli Mesafe Alanı (Oriented Chamfer Matching / Directional SDF).
/// Ayrılabilir 1D Felzenszwalb-Huttenlocher karesel mesafe dönüşümü ile yaklaşık 0.2 ms'de kurulur.
/// </summary>
public sealed class OrientedChamferField
{
    public const int GridSize = 32;
    public const int AngleBins = 8;
    public const float Extent = 2.2f;
    public const float AlphaTheta = 3.2f;
    private const float CellScale = (2f * Extent) / (GridSize - 1);
    private const float MaxDistSq = 1e5f;

    private readonly float[] _dist; // Boyut: GridSize * GridSize * AngleBins (RMS biriminde)

    private OrientedChamferField(float[] dist)
    {
        _dist = dist;
    }

    public static OrientedChamferField Build(GestureDescriptor desc)
    {
        const int total = GridSize * GridSize * AngleBins;
        var grid = new float[total];
        Array.Fill(grid, MaxDistSq);

        for (int s = 0; s < desc.StrokeCount; s++)
        {
            (int start, int count) = desc.Strokes[s];
            for (int k = 0; k < count; k++)
            {
                int i = start + k;
                StampPoint(grid, desc.X[i], desc.Y[i], desc.Tx[i], desc.Ty[i]);

                if (k + 1 < count)
                {
                    float mx = 0.5f * (desc.X[i] + desc.X[i + 1]);
                    float my = 0.5f * (desc.Y[i] + desc.Y[i + 1]);
                    float mtx = desc.Tx[i] + desc.Tx[i + 1];
                    float mty = desc.Ty[i] + desc.Ty[i + 1];
                    StampPoint(grid, mx, my, mtx, mty);
                }
            }
        }

        // Geçiş 1: X ekseni boyunca 1D karesel mesafe dönüşümü
        Span<float> src = stackalloc float[GridSize];
        Span<float> dst = stackalloc float[GridSize];
        for (int y = 0; y < GridSize; y++)
        {
            for (int b = 0; b < AngleBins; b++)
            {
                for (int x = 0; x < GridSize; x++)
                    src[x] = grid[Index(x, y, b)];
                DistanceTransform1D(src, dst, GridSize);
                for (int x = 0; x < GridSize; x++)
                    grid[Index(x, y, b)] = dst[x];
            }
        }

        // Geçiş 2: Y ekseni boyunca 1D karesel mesafe dönüşümü
        for (int x = 0; x < GridSize; x++)
        {
            for (int b = 0; b < AngleBins; b++)
            {
                for (int y = 0; y < GridSize; y++)
                    src[y] = grid[Index(x, y, b)];
                DistanceTransform1D(src, dst, GridSize);
                for (int y = 0; y < GridSize; y++)
                    grid[Index(x, y, b)] = dst[y];
            }
        }

        // Geçiş 3: Dairesel yön ekseni (B=8) + RMS birimine ölçekleme
        Span<float> bSrc = stackalloc float[AngleBins];
        for (int y = 0; y < GridSize; y++)
        {
            for (int x = 0; x < GridSize; x++)
            {
                int baseIdx = (y * GridSize + x) * AngleBins;
                for (int b = 0; b < AngleBins; b++)
                    bSrc[b] = grid[baseIdx + b];

                for (int b = 0; b < AngleBins; b++)
                {
                    float best = MaxDistSq;
                    for (int db = -4; db <= 4; db++)
                    {
                        int nb = (b + db + AngleBins) & (AngleBins - 1);
                        float cand = bSrc[nb] + AlphaTheta * (db * db);
                        if (cand < best) best = cand;
                    }
                    grid[baseIdx + b] = MathF.Sqrt(MathF.Max(0f, best)) * CellScale;
                }
            }
        }

        return new OrientedChamferField(grid);
    }

    public static (float MeanDist, float P95Dist) QueryPoints(OrientedChamferField field, GestureDescriptor points)
        => QueryRotatedPoints(field, points, 0f);

    public static (float Ocm, float OhP95) ComputeBidirectional(
        GestureDescriptor query,
        OrientedChamferField queryField,
        GestureDescriptor template,
        OrientedChamferField templateField,
        float optimalAngleRad)
    {
        var (fwdMean, fwdP95) = QueryRotatedPoints(templateField, query, optimalAngleRad);
        var (bwdMean, bwdP95) = QueryRotatedPoints(queryField, template, -optimalAngleRad);
        return (0.5f * (fwdMean + bwdMean), MathF.Max(fwdP95, bwdP95));
    }

    private static (float MeanDist, float P95Dist) QueryRotatedPoints(
        OrientedChamferField field,
        GestureDescriptor points,
        float angleRad)
    {
        float cos = MathF.Cos(angleRad);
        float sin = MathF.Sin(angleRad);
        Span<float> dists = stackalloc float[GestureDescriptor.NumPoints];
        double sum = 0;

        for (int i = 0; i < GestureDescriptor.NumPoints; i++)
        {
            float px = points.X[i] * cos - points.Y[i] * sin;
            float py = points.X[i] * sin + points.Y[i] * cos;
            float tx = points.Tx[i] * cos - points.Ty[i] * sin;
            float ty = points.Tx[i] * sin + points.Ty[i] * cos;

            float d = field.SampleTrilinearCircular(px, py, tx, ty);
            dists[i] = d;
            sum += d;
        }

        dists.Sort();
        int p95Idx = Math.Clamp((int)MathF.Floor(0.95f * (GestureDescriptor.NumPoints - 1)), 0, GestureDescriptor.NumPoints - 1);
        return ((float)(sum / GestureDescriptor.NumPoints), dists[p95Idx]);
    }

    private float SampleTrilinearCircular(float x, float y, float tx, float ty)
    {
        float fx = ((x + Extent) / (2f * Extent)) * (GridSize - 1);
        float fy = ((y + Extent) / (2f * Extent)) * (GridSize - 1);

        // Izgara dışına taşmalar için taşma mesafesini ekle (uzak noktaları bastırma)
        float outX = 0f;
        if (fx < 0f) { outX = -fx * CellScale; fx = 0f; }
        else if (fx > GridSize - 1) { outX = (fx - (GridSize - 1)) * CellScale; fx = GridSize - 1; }

        float outY = 0f;
        if (fy < 0f) { outY = -fy * CellScale; fy = 0f; }
        else if (fy > GridSize - 1) { outY = (fy - (GridSize - 1)) * CellScale; fy = GridSize - 1; }

        int x0 = Math.Clamp((int)MathF.Floor(fx), 0, GridSize - 2);
        int y0 = Math.Clamp((int)MathF.Floor(fy), 0, GridSize - 2);
        float wx = Math.Clamp(fx - x0, 0f, 1f);
        float wy = Math.Clamp(fy - y0, 0f, 1f);

        float angle = MathF.Atan2(ty, tx); // [-pi, pi]
        float fb = ((angle + MathF.PI) / (2f * MathF.PI)) * AngleBins;
        int b0 = ((int)MathF.Floor(fb)) & (AngleBins - 1);
        int b1 = (b0 + 1) & (AngleBins - 1);
        float wb = fb - MathF.Floor(fb);

        float d00 = Lerp(_dist[Index(x0, y0, b0)], _dist[Index(x0, y0, b1)], wb);
        float d10 = Lerp(_dist[Index(x0 + 1, y0, b0)], _dist[Index(x0 + 1, y0, b1)], wb);
        float d01 = Lerp(_dist[Index(x0, y0 + 1, b0)], _dist[Index(x0, y0 + 1, b1)], wb);
        float d11 = Lerp(_dist[Index(x0 + 1, y0 + 1, b0)], _dist[Index(x0 + 1, y0 + 1, b1)], wb);

        float d0 = Lerp(d00, d10, wx);
        float d1 = Lerp(d01, d11, wx);
        float baseDist = Lerp(d0, d1, wy);

        return outX == 0f && outY == 0f
            ? baseDist
            : MathF.Sqrt(baseDist * baseDist + outX * outX + outY * outY);
    }

    private static void StampPoint(float[] grid, float x, float y, float tx, float ty)
    {
        float fx = ((x + Extent) / (2f * Extent)) * (GridSize - 1);
        float fy = ((y + Extent) / (2f * Extent)) * (GridSize - 1);
        int gx = Math.Clamp((int)MathF.Round(fx), 0, GridSize - 1);
        int gy = Math.Clamp((int)MathF.Round(fy), 0, GridSize - 1);

        float angle = MathF.Atan2(ty, tx);
        int b = ((int)MathF.Round(((angle + MathF.PI) / (2f * MathF.PI)) * AngleBins)) & (AngleBins - 1);
        grid[Index(gx, gy, b)] = 0f;
    }

    private static void DistanceTransform1D(ReadOnlySpan<float> f, Span<float> d, int n)
    {
        Span<int> v = stackalloc int[n];
        Span<float> z = stackalloc float[n + 1];
        int k = 0;
        v[0] = 0;
        z[0] = float.NegativeInfinity;
        z[1] = float.PositiveInfinity;

        for (int q = 1; q < n; q++)
        {
            float fq = f[q];
            float s;
            while (true)
            {
                int vk = v[k];
                s = ((fq + q * q) - (f[vk] + vk * vk)) / (2f * (q - vk));
                if (s > z[k]) break;
                k--;
            }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = float.PositiveInfinity;
        }

        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            int vk = v[k];
            float diff = q - vk;
            d[q] = diff * diff + f[vk];
        }
    }

    private static int Index(int x, int y, int b) => (y * GridSize + x) * AngleBins + b;
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
