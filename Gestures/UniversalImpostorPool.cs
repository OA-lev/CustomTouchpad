#nullable enable
using System;
using System.Collections.Generic;

namespace CustomTouchpad;

/// <summary>
/// Açık-küme T-Norm (Z_OOD) skoru ve sınıf eşiği kalibrasyonu için gömülü evrensel sahtekar eğri havuzu.
/// Harici dosya gerektirmez; açılışta prosedürel olarak tek sefer üretilir.
/// </summary>
public static class UniversalImpostorPool
{
    public sealed record ImpostorEntry(string Tag, GestureDescriptor Descriptor, OrientedChamferField Field);

    private static readonly Lazy<ImpostorEntry[]> Pool = new(BuildPool);

    public static IReadOnlyList<ImpostorEntry> Entries => Pool.Value;

    public static float ComputeTNormZ(
        GestureDescriptor query,
        OrientedChamferField queryField,
        float candidateOcm,
        bool[]? excludedMask,
        int preferredStrokeCount)
    {
        var entries = Pool.Value;
        double sum = 0;
        double sumSq = 0;
        int count = 0;

        // Önce aynı çizgi sayısındaki sahtekarlardan örnek al (ör. çok çizgiliye çok çizgili, tek çizgiliye tek çizgili)
        for (int pass = 0; pass < 2 && count < 12; pass++)
        {
            bool matchStroke = pass == 0;
            sum = 0;
            sumSq = 0;
            count = 0;

            for (int i = 0; i < entries.Length; i++)
            {
                if (excludedMask != null && i < excludedMask.Length && excludedMask[i])
                    continue;
                var imp = entries[i];
                if (matchStroke && imp.Descriptor.StrokeCount != preferredStrokeCount)
                    continue;

                float angle = GestureDtw.ComputeBoundedProcrustesAngle(query, imp.Descriptor);
                var (ocm, _) = OrientedChamferField.ComputeBidirectional(
                    query, queryField, imp.Descriptor, imp.Field, angle);
                sum += ocm;
                sumSq += ocm * ocm;
                count++;
            }
        }

        if (count < 4) return 3.0f;

        double mean = sum / count;
        double variance = Math.Max(0.0, sumSq / count - mean * mean);
        float sigma = MathF.Max((float)Math.Sqrt(variance), 0.085f);
        return (float)((mean - candidateOcm) / sigma);
    }

    private static ImpostorEntry[] BuildPool()
    {
        var list = new List<ImpostorEntry>(52);

        void Add(string tag, List<PointF2D> pts)
        {
            if (GestureDescriptor.TryExtract(pts, trimHooks: false, out var desc, out _))
                list.Add(new ImpostorEntry(tag, desc, OrientedChamferField.Build(desc)));
        }

        // 1) 8 yönde düz çizgiler
        for (int k = 0; k < 8; k++)
        {
            float ang = k * MathF.PI / 4f;
            Add($"line_{k}", SampleParametric(40, t => (MathF.Cos(ang) * (t - 0.5f) * 200f, MathF.Sin(ang) * (t - 0.5f) * 200f)));
        }

        // 2) 4 ana yönde yumuşak yaylar + 4 ters kavis
        for (int k = 0; k < 8; k++)
        {
            float baseAng = k * MathF.PI / 4f;
            float ca = MathF.Cos(baseAng), sa = MathF.Sin(baseAng);
            float dir = (k % 2 == 0) ? 1f : -1f;
            Add($"arc_{k}", SampleParametric(44, t =>
            {
                float lx = (t - 0.5f) * 200f;
                float ly = dir * 65f * MathF.Sin(MathF.PI * t);
                return (lx * ca - ly * sa, lx * sa + ly * ca);
            }));
        }

        // 3) 4 yönde V şekli (yukarı/aşağı/sağ/sol)
        Add("v_down", Polyline((0, 0), (50, 110), (100, 0)));
        Add("v_up", Polyline((0, 110), (50, 0), (100, 110)));
        Add("v_right", Polyline((0, 0), (110, 50), (0, 100)));
        Add("v_left", Polyline((110, 0), (0, 50), (110, 100)));

        // 4) 4 yönde U şekli
        Add("u_down", SampleParametric(48, t =>
        {
            float ang = MathF.PI * (1f - t);
            return (60f * MathF.Cos(ang), 90f * MathF.Sin(ang));
        }));
        Add("u_up", SampleParametric(48, t =>
        {
            float ang = MathF.PI * t;
            return (60f * MathF.Cos(ang), -90f * MathF.Sin(ang));
        }));
        Add("u_right", SampleParametric(48, t =>
        {
            float ang = -MathF.PI * 0.5f + MathF.PI * t;
            return (90f * MathF.Cos(ang), 60f * MathF.Sin(ang));
        }));
        Add("u_left", SampleParametric(48, t =>
        {
            float ang = MathF.PI * 0.5f + MathF.PI * t;
            return (-90f * MathF.Cos(ang), 60f * MathF.Sin(ang));
        }));

        // 5) S, ters-S, Z, N, W, M
        Add("s_shape", SampleParametric(56, t => (65f * MathF.Sin(2f * MathF.PI * t), t * 180f)));
        Add("s_rev", SampleParametric(56, t => (-65f * MathF.Sin(2f * MathF.PI * t), t * 180f)));
        Add("z_shape", Polyline((0, 0), (120, 0), (0, 120), (120, 120)));
        Add("n_shape", Polyline((0, 120), (0, 0), (120, 120), (120, 0)));
        Add("w_shape", Polyline((0, 0), (35, 110), (70, 20), (105, 110), (140, 0)));
        Add("m_shape", Polyline((0, 110), (35, 0), (70, 90), (105, 0), (140, 110)));

        // 6) Çember / ilmek (CW & CCW), spiral ve 8-figürü
        Add("circle_cw", SampleParametric(56, t => (80f * MathF.Cos(2f * MathF.PI * t), 80f * MathF.Sin(2f * MathF.PI * t))));
        Add("circle_ccw", SampleParametric(56, t => (80f * MathF.Cos(-2f * MathF.PI * t), 80f * MathF.Sin(-2f * MathF.PI * t))));
        Add("loop_alpha", SampleParametric(60, t =>
        {
            float ang = -MathF.PI * 0.25f + 2.15f * MathF.PI * t;
            float r = 68f + 16f * t;
            return (r * MathF.Cos(ang), r * MathF.Sin(ang));
        }));
        Add("figure8", SampleParametric(64, t => (75f * MathF.Sin(2f * MathF.PI * t), 110f * MathF.Sin(4f * MathF.PI * t))));
        Add("spiral", SampleParametric(64, t =>
        {
            float ang = 3.2f * MathF.PI * t;
            float r = 20f + 85f * t;
            return (r * MathF.Cos(ang), r * MathF.Sin(ang));
        }));
        Add("zigzag", Polyline((0, 0), (40, 60), (80, 0), (120, 60), (160, 0)));

        // 7) 10 adet deterministik rastgele düzgün spline karalaması
        for (int s = 0; s < 10; s++)
        {
            uint seed = (uint)(0x51A7F3u + s * 97813u);
            var ctrl = new (float X, float Y)[5];
            for (int c = 0; c < 5; c++)
            {
                ctrl[c] = (NextUnit(ref seed) * 110f, NextUnit(ref seed) * 110f);
            }
            Add($"scribble_{s}", SampleCatmullRom(56, ctrl));
        }

        // 8) 6 adet çok çizgili (2 çizgili) evrensel şekil
        Add("plus_2", MultiStroke(
            new[] { (0f, 60f), (120f, 60f) },
            new[] { (60f, 0f), (60f, 120f) }));
        Add("cross_2", MultiStroke(
            new[] { (0f, 0f), (120f, 120f) },
            new[] { (120f, 0f), (0f, 120f) }));
        Add("equals_2", MultiStroke(
            new[] { (0f, 30f), (120f, 30f) },
            new[] { (0f, 90f), (120f, 90f) }));
        Add("t_2", MultiStroke(
            new[] { (0f, 0f), (120f, 0f) },
            new[] { (60f, 0f), (60f, 120f) }));
        Add("angle_2", MultiStroke(
            new[] { (0f, 100f), (60f, 0f) },
            new[] { (60f, 0f), (120f, 100f) }));
        Add("slash_v_2", MultiStroke(
            new[] { (0f, 0f), (100f, 40f) },
            new[] { (100f, 100f), (0f, 50f) }));

        return list.ToArray();
    }

    private static List<PointF2D> SampleParametric(int count, Func<float, (float X, float Y)> fn)
    {
        var pts = new List<PointF2D>(count);
        for (int i = 0; i < count; i++)
        {
            float t = (float)i / (count - 1);
            var (x, y) = fn(t);
            pts.Add(new PointF2D(x + 150f, y + 150f, 0));
        }
        return pts;
    }

    private static List<PointF2D> Polyline(params (float X, float Y)[] vertices)
    {
        var pts = new List<PointF2D>(48);
        for (int v = 0; v < vertices.Length - 1; v++)
        {
            var a = vertices[v];
            var b = vertices[v + 1];
            int steps = 12;
            for (int i = 0; i < steps; i++)
            {
                float t = (float)i / steps;
                pts.Add(new PointF2D(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, 0));
            }
        }
        pts.Add(new PointF2D(vertices[^1].X, vertices[^1].Y, 0));
        return pts;
    }

    private static List<PointF2D> MultiStroke(params (float X, float Y)[][] strokes)
    {
        var pts = new List<PointF2D>(64);
        for (int s = 0; s < strokes.Length; s++)
        {
            var seg = strokes[s];
            for (int v = 0; v < seg.Length - 1; v++)
            {
                var a = seg[v];
                var b = seg[v + 1];
                for (int i = 0; i <= 15; i++)
                {
                    float t = i / 15f;
                    pts.Add(new PointF2D(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, s));
                }
            }
        }
        return pts;
    }

    private static List<PointF2D> SampleCatmullRom(int count, (float X, float Y)[] ctrl)
    {
        var pts = new List<PointF2D>(count);
        int segs = ctrl.Length - 1;
        for (int i = 0; i < count; i++)
        {
            float u = (float)i / (count - 1) * segs;
            int idx = Math.Clamp((int)MathF.Floor(u), 0, segs - 1);
            float t = u - idx;
            var p0 = ctrl[Math.Max(0, idx - 1)];
            var p1 = ctrl[idx];
            var p2 = ctrl[idx + 1];
            var p3 = ctrl[Math.Min(segs, idx + 2)];
            float t2 = t * t, t3 = t2 * t;
            float x = 0.5f * ((2f * p1.X) + (-p0.X + p2.X) * t +
                (2f * p0.X - 5f * p1.X + 4f * p2.X - p3.X) * t2 +
                (-p0.X + 3f * p1.X - 3f * p2.X + p3.X) * t3);
            float y = 0.5f * ((2f * p1.Y) + (-p0.Y + p2.Y) * t +
                (2f * p0.Y - 5f * p1.Y + 4f * p2.Y - p3.Y) * t2 +
                (-p0.Y + 3f * p1.Y - 3f * p2.Y + p3.Y) * t3);
            pts.Add(new PointF2D(x + 150f, y + 150f, 0));
        }
        return pts;
    }

    private static float NextUnit(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state & 0xFFFF) / 32767.5f - 1f;
    }
}
