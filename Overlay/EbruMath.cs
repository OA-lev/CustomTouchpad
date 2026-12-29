#nullable enable
using System;

namespace CustomTouchpad;

public readonly record struct EbruRgb(byte R, byte G, byte B);

public sealed record EbruPigment(
    int Id,
    string Name,
    int Hue,
    string Family,
    EbruRgb Core,
    EbruRgb Mid,
    EbruRgb Halo);

public static class EbruPigments
{
    public static readonly EbruPigment[] All =
    {
        new(0, "Lahore Indigo",    210, "cool",    Rgb(0x163357), Rgb(0x265C82), Rgb(0x549BB8)),
        new(1, "Terracotta Ochre",   8, "warm",    Rgb(0x78271E), Rgb(0xA83E2E), Rgb(0xD96E55)),
        new(2, "Emerald Pine",     153, "cool",    Rgb(0x1A593E), Rgb(0x2D825D), Rgb(0x5FB88D)),
        new(3, "Saffron Gold",      36, "bright",  Rgb(0xAD6B0E), Rgb(0xD9911E), Rgb(0xF2C057)),
        new(4, "Tyrian Purple",    292, "deep",    Rgb(0x4E2454), Rgb(0x7D3C85), Rgb(0xB36EB8)),
        new(5, "Turquoise Oxide",  189, "bright",  Rgb(0x165F6E), Rgb(0x288E9E), Rgb(0x62C2CE)),
        new(6, "Burnt Umber",       24, "earth",   Rgb(0x6B3B1E), Rgb(0x995830), Rgb(0xC9895B)),
        new(7, "Crimson Rose",     345, "warm",    Rgb(0x82273D), Rgb(0xB5415C), Rgb(0xE0758E)),
        new(8, "Olive Moss",        84, "earth",   Rgb(0x445924), Rgb(0x69853A), Rgb(0x9BB864)),
        new(9, "Slate Ink",        215, "neutral", Rgb(0x313B45), Rgb(0x526170), Rgb(0x899BAD))
    };

    private static EbruRgb Rgb(uint hex)
        => new((byte)((hex >> 16) & 0xFF), (byte)((hex >> 8) & 0xFF), (byte)(hex & 0xFF));

    public static bool IsHarmoniousPair(EbruPigment a, EbruPigment b)
    {
        if (a.Id == b.Id) return false;
        if (a.Family == "earth" && b.Family == "earth") return false;
        if ((a.Id == 0 && b.Id == 9) || (a.Id == 9 && b.Id == 0)) return false;
        if ((a.Id == 1 && b.Id == 6) || (a.Id == 6 && b.Id == 1)) return false;
        if ((a.Id == 1 && b.Id == 7) || (a.Id == 7 && b.Id == 1)) return false;
        if ((a.Id == 0 && b.Id == 5) || (a.Id == 5 && b.Id == 0)) return false;
        if (a.Family == "neutral" || b.Family == "neutral")
        {
            var other = a.Family == "neutral" ? b : a;
            return other.Id != 0 && other.Id != 8;
        }
        int dh = Math.Abs(a.Hue - b.Hue);
        if (dh > 180) dh = 360 - dh;
        return dh >= 52;
    }

    public static (EbruPigment A, EbruPigment B) PickHarmonicPair(Random rng, ref string lastPairKey, int? avoidId = null)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            int idxA = rng.Next(All.Length);
            int idxB = rng.Next(All.Length);
            var pA = All[idxA];
            var pB = All[idxB];
            if (!IsHarmoniousPair(pA, pB)) continue;
            string key = idxA < idxB ? $"{idxA}-{idxB}" : $"{idxB}-{idxA}";
            if (key == lastPairKey) continue;
            if (avoidId.HasValue && attempt < 25 && (idxA == avoidId.Value || idxB == avoidId.Value)) continue;
            lastPairKey = key;
            return (pA, pB);
        }
        return (All[0], All[3]);
    }
}

public static class EbruNoise
{
    private static readonly byte[] Perm = new byte[512];
    private static readonly float[] Val = new float[256];

    static EbruNoise()
    {
        uint s = 133791;
        float Rand()
        {
            s = unchecked(s * 1664525u + 1013904223u);
            return s / 4294967296f;
        }

        byte[] p = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            p[i] = (byte)i;
            Val[i] = Rand();
        }
        for (int i = 255; i > 0; i--)
        {
            int j = (int)(Rand() * (i + 1));
            if (j > i) j = i;
            (p[i], p[j]) = (p[j], p[i]);
        }
        for (int i = 0; i < 512; i++)
            Perm[i] = p[i & 255];
    }

    public static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    public static float Lerp(float a, float b, float t) => a + (b - a) * t;

    public static float Smoothstep(float e0, float e1, float x)
    {
        float t = Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    public static float EaseOutCubic(float t)
    {
        float inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    public static float EaseInOutSine(float t) => 0.5f - 0.5f * MathF.Cos(MathF.PI * t);

    public static float Noise2D(float x, float y)
    {
        int xi = (int)MathF.Floor(x);
        int yi = (int)MathF.Floor(y);
        float fx = x - xi;
        float fy = y - yi;
        float ux = fx * fx * (3f - 2f * fx);
        float uy = fy * fy * (3f - 2f * fy);

        int X = xi & 255;
        int Y = yi & 255;

        float aa = Val[Perm[Perm[X] + Y]];
        float ba = Val[Perm[Perm[X + 1] + Y]];
        float ab = Val[Perm[Perm[X] + Y + 1]];
        float bb = Val[Perm[Perm[X + 1] + Y + 1]];

        float nx0 = aa + (ba - aa) * ux;
        float nx1 = ab + (bb - ab) * ux;
        return nx0 + (nx1 - nx0) * uy;
    }

    public static float Fbm2(float x, float y)
        => Noise2D(x, y) * 0.667f + Noise2D(x * 2.04f + 19.7f, y * 2.04f + 37.3f) * 0.333f;

    public static void SampleMarbledRgb(
        float wx,
        float wy,
        EbruPigment pA,
        EbruPigment pB,
        float seedX,
        float seedY,
        float scale,
        float bias,
        float edgeFactor,
        out byte r,
        out byte g,
        out byte b)
    {
        float sx = wx * scale + seedX;
        float sy = wy * scale + seedY;
        float qx = Fbm2(sx, sy);
        float qy = Fbm2(sx + 5.2f, sy + 1.3f);
        float warp = Fbm2(sx + 2.35f * qx, sy + 2.35f * qy);
        float vein = Clamp(warp + bias, 0f, 1f);

        float mixB = Smoothstep(0.37f, 0.63f, vein);
        float internalTone = Smoothstep(0.18f, 0.85f, qx * 0.6f + qy * 0.4f);
        float seamHighlight = MathF.Max(0f, 1f - MathF.Abs(mixB * 2f - 1f) * 2.4f) * 0.34f;
        float rimSheen = Smoothstep(0.45f, 0.98f, edgeFactor) * 0.72f;
        float sheen = Clamp(rimSheen + seamHighlight, 0f, 0.88f);

        float aR = Lerp(pA.Core.R, pA.Mid.R, internalTone);
        float aG = Lerp(pA.Core.G, pA.Mid.G, internalTone);
        float aB = Lerp(pA.Core.B, pA.Mid.B, internalTone);

        float bR = Lerp(pB.Core.R, pB.Mid.R, internalTone);
        float bG = Lerp(pB.Core.G, pB.Mid.G, internalTone);
        float bB = Lerp(pB.Core.B, pB.Mid.B, internalTone);

        float baseR = Lerp(aR, bR, mixB);
        float baseG = Lerp(aG, bG, mixB);
        float baseB = Lerp(aB, bB, mixB);

        float haloR = Lerp(pA.Halo.R, pB.Halo.R, mixB);
        float haloG = Lerp(pA.Halo.G, pB.Halo.G, mixB);
        float haloB = Lerp(pA.Halo.B, pB.Halo.B, mixB);

        r = (byte)(int)Clamp(Lerp(baseR, haloR, sheen), 0f, 255f);
        g = (byte)(int)Clamp(Lerp(baseG, haloG, sheen), 0f, 255f);
        b = (byte)(int)Clamp(Lerp(baseB, haloB, sheen), 0f, 255f);
    }
}

public static class EbruBrushMasks
{
    public const int MaskSize = 64;

    public static readonly byte[][] CoreMasks = BuildCoreMasks();
    public static readonly byte[][] HaloMasks = BuildHaloMasks();

    private static byte[][] BuildCoreMasks()
    {
        var masks = new byte[8][];
        const float half = MaskSize * 0.5f;
        const float baseR = 26.5f;

        static float Notch(float a, float target, float w, float d)
        {
            float diff = MathF.Atan2(MathF.Sin(a - target), MathF.Cos(a - target));
            return d * MathF.Exp(-(diff * diff) / (2f * w * w));
        }

        for (int m = 0; m < 8; m++)
        {
            var mask = new byte[MaskSize * MaskSize];
            float rot = (m / 8f) * MathF.PI * 2f + (m & 1) * 0.21f;
            float n1 = rot + 0.35f;
            float n2 = rot + 2.45f;
            float n3 = rot + 4.35f;

            for (int y = 0; y < MaskSize; y++)
            {
                float dy = y - half + 0.5f;
                for (int x = 0; x < MaskSize; x++)
                {
                    float dx = x - half + 0.5f;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    float ang = MathF.Atan2(dy, dx);

                    float wobble =
                        0.08f * MathF.Sin(2f * (ang - rot)) +
                        0.055f * MathF.Cos(3f * (ang - rot) + 0.7f) +
                        0.035f * MathF.Sin(5f * (ang - rot) - 0.4f);

                    float bristles = Notch(ang, n1, 0.16f, 0.14f)
                                   + Notch(ang, n2, 0.14f, 0.11f)
                                   + Notch(ang, n3, 0.19f, 0.10f);

                    float effR = baseR * (1f + wobble - bristles);
                    float norm = dist / effR;
                    float a = 0f;
                    if (norm < 1.0f)
                    {
                        float edge = norm > 0.74f ? 1f - (norm - 0.74f) / 0.26f : 1f;
                        float smoothEdge = edge * edge * (3f - 2f * edge);
                        float rim = 0.85f + 0.15f * MathF.Exp(-MathF.Pow((norm - 0.73f) / 0.15f, 2f));
                        float fiber = 0.91f + 0.09f * MathF.Sin(dx * 0.58f + dy * 0.37f + m * 1.7f);
                        a = EbruNoise.Clamp(smoothEdge * rim * fiber, 0f, 1f);
                    }
                    mask[y * MaskSize + x] = (byte)(int)(a * 255f);
                }
            }
            masks[m] = mask;
        }
        return masks;
    }

    private static byte[][] BuildHaloMasks()
    {
        var masks = new byte[4][];
        const float half = MaskSize * 0.5f;
        const float baseR = 28.5f;

        for (int m = 0; m < 4; m++)
        {
            var mask = new byte[MaskSize * MaskSize];
            float rot = (m / 4f) * MathF.PI * 2f;

            for (int y = 0; y < MaskSize; y++)
            {
                float dy = y - half + 0.5f;
                for (int x = 0; x < MaskSize; x++)
                {
                    float dx = x - half + 0.5f;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    float ang = MathF.Atan2(dy, dx);
                    float organic = 0.08f * MathF.Sin(2f * (ang - rot) + 0.4f)
                                  + 0.06f * MathF.Cos(3f * (ang - rot) - 0.5f);
                    float norm = dist / (baseR * (1f + organic));
                    float a = 0f;
                    if (norm < 1.0f)
                    {
                        float ring = 0.35f + 0.65f * MathF.Exp(-MathF.Pow((norm - 0.72f) / 0.17f, 2f));
                        float fade = norm > 0.62f ? MathF.Pow(1f - (norm - 0.62f) / 0.38f, 1.5f) : 1f;
                        float grain = 0.82f + 0.18f * EbruNoise.Noise2D(x * 0.35f + m * 11f, y * 0.35f);
                        a = EbruNoise.Clamp(ring * fade * grain, 0f, 1f);
                    }
                    mask[y * MaskSize + x] = (byte)(int)(a * 255f);
                }
            }
            masks[m] = mask;
        }
        return masks;
    }
}
