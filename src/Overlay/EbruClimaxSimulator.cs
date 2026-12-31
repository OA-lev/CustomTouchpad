#nullable enable
using System;
using System.Collections.Generic;

namespace CustomTouchpad;

public sealed class EbruClimaxSimulator
{
    private readonly struct Vortex
    {
        public readonly float X, Y, Sign, Radius, Strength, Burst;
        public Vortex(float x, float y, float sign, float radius, float strength, float burst)
        {
            X = x; Y = y; Sign = sign; Radius = radius; Strength = strength; Burst = burst;
        }
    }

    private readonly int _maxSimDim;
    private const int VelGridStep = 4;

    private float[] _origPremul = Array.Empty<float>();
    private float[] _bufA = Array.Empty<float>();
    private float[] _bufB = Array.Empty<float>();
    private float[] _tmpBlur = Array.Empty<float>();
    private byte[] _outRgba = Array.Empty<byte>();
    private float[] _velX = Array.Empty<float>();
    private float[] _velY = Array.Empty<float>();
    private readonly List<Vortex> _vortices = new(8);

    private long _startMs;
    private long _lastStepMs;
    private int _durationMs = 900;
    private int _simW, _simH, _velW, _velH;
    private float _scale = 1f;
    private float _centroidX, _centroidY;
    private float _noiseSeed;

    public bool Active { get; private set; }
    public bool IsValidMode { get; private set; }
    public int DstX { get; private set; }
    public int DstY { get; private set; }
    public int DstW { get; private set; }
    public int DstH { get; private set; }

    public EbruClimaxSimulator(int maxSimDim)
    {
        _maxSimDim = Math.Max(32, maxSimDim);
    }

    public void Stop() => Active = false;

    public bool Start(
        byte[] srcRgba,
        int srcW,
        int srcH,
        int bx,
        int by,
        int bw,
        int bh,
        bool valid,
        int durationMs,
        long nowMs,
        Random rng,
        IReadOnlyList<float>? spineSeeds = null)
    {
        int pad = valid ? 24 : 44;
        int x0 = Math.Max(0, bx - pad);
        int y0 = Math.Max(0, by - pad);
        int x1 = Math.Min(srcW, bx + bw + pad);
        int y1 = Math.Min(srcH, by + bh + pad);
        int rw = x1 - x0;
        int rh = y1 - y0;
        if (rw < 4 || rh < 4) return false;

        int maxSide = Math.Max(rw, rh);
        float scale = maxSide > _maxSimDim ? (float)_maxSimDim / maxSide : 1f;
        int sw = Math.Max(8, (int)MathF.Round(rw * scale));
        int sh = Math.Max(8, (int)MathF.Round(rh * scale));

        int len = sw * sh * 4;
        if (_origPremul.Length < len)
        {
            _origPremul = new float[len];
            _bufA = new float[len];
            _bufB = new float[len];
            _tmpBlur = new float[len];
            _outRgba = new byte[len];
        }

        float sumW = 0f, sumX = 0f, sumY = 0f;
        var inkCoords = new List<int>(256);

        // Downsample straight RGBA region from srcRgba into premultiplied float buffer
        float invScaleX = (float)rw / sw;
        float invScaleY = (float)rh / sh;

        for (int y = 0; y < sh; y++)
        {
            float sy = y0 + (y + 0.5f) * invScaleY - 0.5f;
            int sy0 = Math.Clamp((int)MathF.Floor(sy), y0, y1 - 1);
            int sy1 = Math.Min(sy0 + 1, y1 - 1);
            float fy = Math.Clamp(sy - sy0, 0f, 1f);
            float omy = 1f - fy;

            for (int x = 0; x < sw; x++)
            {
                float sx = x0 + (x + 0.5f) * invScaleX - 0.5f;
                int sx0 = Math.Clamp((int)MathF.Floor(sx), x0, x1 - 1);
                int sx1 = Math.Min(sx0 + 1, x1 - 1);
                float fx = Math.Clamp(sx - sx0, 0f, 1f);
                float omx = 1f - fx;

                float w00 = omx * omy;
                float w10 = fx * omy;
                float w01 = omx * fy;
                float w11 = fx * fy;

                int i00 = (sy0 * srcW + sx0) * 4;
                int i10 = (sy0 * srcW + sx1) * 4;
                int i01 = (sy1 * srcW + sx0) * 4;
                int i11 = (sy1 * srcW + sx1) * 4;

                float a00 = srcRgba[i00 + 3];
                float a10 = srcRgba[i10 + 3];
                float a01 = srcRgba[i01 + 3];
                float a11 = srcRgba[i11 + 3];
                float a = a00 * w00 + a10 * w10 + a01 * w01 + a11 * w11;

                int oi = (y * sw + x) * 4;
                if (a > 0.5f)
                {
                    float af00 = a00 * (1f / 255f) * w00;
                    float af10 = a10 * (1f / 255f) * w10;
                    float af01 = a01 * (1f / 255f) * w01;
                    float af11 = a11 * (1f / 255f) * w11;

                    _origPremul[oi]     = srcRgba[i00]     * af00 + srcRgba[i10]     * af10 + srcRgba[i01]     * af01 + srcRgba[i11]     * af11;
                    _origPremul[oi + 1] = srcRgba[i00 + 1] * af00 + srcRgba[i10 + 1] * af10 + srcRgba[i01 + 1] * af01 + srcRgba[i11 + 1] * af11;
                    _origPremul[oi + 2] = srcRgba[i00 + 2] * af00 + srcRgba[i10 + 2] * af10 + srcRgba[i01 + 2] * af01 + srcRgba[i11 + 2] * af11;
                    _origPremul[oi + 3] = a;

                    sumW += a;
                    sumX += x * a;
                    sumY += y * a;
                    if (a > 90f && ((x + y * 3) & 7) == 0)
                    {
                        inkCoords.Add(x);
                        inkCoords.Add(y);
                    }
                }
                else
                {
                    _origPremul[oi] = _origPremul[oi + 1] = _origPremul[oi + 2] = _origPremul[oi + 3] = 0f;
                }
            }
        }

        if (sumW < 10f) return false;

        Array.Copy(_origPremul, _bufA, len);
        _centroidX = sumX / sumW;
        _centroidY = sumY / sumW;

        DstX = x0;
        DstY = y0;
        DstW = rw;
        DstH = rh;
        _simW = sw;
        _simH = sh;
        _scale = scale;
        IsValidMode = valid;
        _durationMs = Math.Max(60, durationMs);
        _startMs = nowMs;
        _lastStepMs = nowMs;
        _noiseSeed = (float)(rng.NextDouble() * 140.0 + 10.0);

        if (!valid)
        {
            _velW = (int)Math.Ceiling((double)sw / VelGridStep) + 2;
            _velH = (int)Math.Ceiling((double)sh / VelGridStep) + 2;
            int velLen = _velW * _velH;
            if (_velX.Length < velLen)
            {
                _velX = new float[velLen];
                _velY = new float[velLen];
            }

            _vortices.Clear();
            const int targetCount = 7;
            if (spineSeeds != null && spineSeeds.Count >= 2)
            {
                int pairCount = spineSeeds.Count / 2;
                for (int k = 0; k < targetCount; k++)
                {
                    int sIdx = Math.Clamp((int)Math.Floor((k + 0.5) / targetCount * pairCount), 0, pairCount - 1) * 2;
                    float vx = EbruNoise.Clamp((spineSeeds[sIdx] - x0) * scale + (float)(rng.NextDouble() - 0.5) * 14f, 6f, sw - 6f);
                    float vy = EbruNoise.Clamp((spineSeeds[sIdx + 1] - y0) * scale + (float)(rng.NextDouble() - 0.5) * 14f, 6f, sh - 6f);
                    _vortices.Add(new Vortex(
                        vx, vy,
                        k % 2 == 0 ? 1f : -1f,
                        (20f + (float)rng.NextDouble() * 24f) * MathF.Max(0.75f, scale),
                        7.5f + (float)rng.NextDouble() * 5.2f,
                        2.0f + (float)rng.NextDouble() * 2.2f));
                }
            }
            else if (inkCoords.Count >= 2)
            {
                int pairCount = inkCoords.Count >> 1;
                for (int k = 0; k < targetCount; k++)
                {
                    int pick = rng.Next(pairCount) * 2;
                    _vortices.Add(new Vortex(
                        inkCoords[pick] + (float)(rng.NextDouble() - 0.5) * 10f,
                        inkCoords[pick + 1] + (float)(rng.NextDouble() - 0.5) * 10f,
                        k % 2 == 0 ? 1f : -1f,
                        (22f + (float)rng.NextDouble() * 24f) * MathF.Max(0.75f, scale),
                        7.8f + (float)rng.NextDouble() * 5.0f,
                        2.2f + (float)rng.NextDouble() * 2.0f));
                }
            }
        }

        Active = true;
        return true;
    }

    public bool StepAndBlit(byte[] dstRgba, int dstW, int dstH, long nowMs, float turbMult = 1.0f)
    {
        if (!Active) return false;
        float p = EbruNoise.Clamp((float)(nowMs - _startMs) / _durationMs, 0f, 1f);
        if (p >= 1f)
        {
            Active = false;
            ClearRegion(dstRgba, dstW, dstH);
            return false;
        }

        if (IsValidMode)
        {
            StepValid(p);
        }
        else
        {
            float dtNorm = EbruNoise.Clamp((nowMs - _lastStepMs) / 16.67f, 0.35f, 2.2f);
            _lastStepMs = nowMs;
            StepInvalid(p, dtNorm, turbMult);
        }

        BlitUpscaled(dstRgba, dstW, dstH);
        return true;
    }

    public void ClearRegion(byte[] dstRgba, int dstW, int dstH)
    {
        int x0 = Math.Clamp(DstX, 0, dstW);
        int y0 = Math.Clamp(DstY, 0, dstH);
        int x1 = Math.Clamp(DstX + DstW, 0, dstW);
        int y1 = Math.Clamp(DstY + DstH, 0, dstH);
        if (x1 <= x0 || y1 <= y0) return;
        int spanBytes = (x1 - x0) * 4;
        for (int y = y0; y < y1; y++)
            Array.Clear(dstRgba, (y * dstW + x0) * 4, spanBytes);
    }

    private void BlitUpscaled(byte[] dstRgba, int dstW, int dstH)
    {
        int rw = DstW;
        int rh = DstH;
        int sw = _simW;
        int sh = _simH;
        float scaleX = (float)sw / rw;
        float scaleY = (float)sh / rh;

        for (int dy = 0; dy < rh; dy++)
        {
            int dstRowY = DstY + dy;
            if ((uint)dstRowY >= (uint)dstH) continue;

            float sy = (dy + 0.5f) * scaleY - 0.5f;
            int y0 = Math.Clamp((int)MathF.Floor(sy), 0, sh - 1);
            int y1 = Math.Min(y0 + 1, sh - 1);
            float fy = Math.Clamp(sy - y0, 0f, 1f);
            float omy = 1f - fy;

            int rowBase = dstRowY * dstW;
            int simRow0 = y0 * sw;
            int simRow1 = y1 * sw;

            for (int dx = 0; dx < rw; dx++)
            {
                int dstColX = DstX + dx;
                if ((uint)dstColX >= (uint)dstW) continue;

                int di = (rowBase + dstColX) * 4;
                if (sw == rw && sh == rh)
                {
                    int si = (dy * sw + dx) * 4;
                    dstRgba[di]     = _outRgba[si];
                    dstRgba[di + 1] = _outRgba[si + 1];
                    dstRgba[di + 2] = _outRgba[si + 2];
                    dstRgba[di + 3] = _outRgba[si + 3];
                    continue;
                }

                float sx = (dx + 0.5f) * scaleX - 0.5f;
                int x0 = Math.Clamp((int)MathF.Floor(sx), 0, sw - 1);
                int x1 = Math.Min(x0 + 1, sw - 1);
                float fx = Math.Clamp(sx - x0, 0f, 1f);
                float omx = 1f - fx;

                float w00 = omx * omy;
                float w10 = fx * omy;
                float w01 = omx * fy;
                float w11 = fx * fy;

                int i00 = (simRow0 + x0) * 4;
                int i10 = (simRow0 + x1) * 4;
                int i01 = (simRow1 + x0) * 4;
                int i11 = (simRow1 + x1) * 4;

                dstRgba[di]     = (byte)(int)(_outRgba[i00]     * w00 + _outRgba[i10]     * w10 + _outRgba[i01]     * w01 + _outRgba[i11]     * w11);
                dstRgba[di + 1] = (byte)(int)(_outRgba[i00 + 1] * w00 + _outRgba[i10 + 1] * w10 + _outRgba[i01 + 1] * w01 + _outRgba[i11 + 1] * w11);
                dstRgba[di + 2] = (byte)(int)(_outRgba[i00 + 2] * w00 + _outRgba[i10 + 2] * w10 + _outRgba[i01 + 2] * w01 + _outRgba[i11 + 2] * w11);
                dstRgba[di + 3] = (byte)(int)(_outRgba[i00 + 3] * w00 + _outRgba[i10 + 3] * w10 + _outRgba[i01 + 3] * w01 + _outRgba[i11 + 3] * w11);
            }
        }
    }

    private void StepValid(float p)
    {
        int w = _simW;
        int h = _simH;
        float[] orig = _origPremul;
        float[] expanded = _bufA;
        float[] blurred = _bufB;
        float[] tmp = _tmpBlur;

        float grow = 1f + 0.036f * EbruNoise.EaseOutCubic(p);
        float invGrow = 1f / grow;
        float cx = _centroidX;
        float cy = _centroidY;

        for (int y = 0; y < h; y++)
        {
            float sy = cy + (y - cy) * invGrow;
            int y0 = (int)MathF.Floor(sy);
            float fy = sy - y0;
            int y1 = y0 + 1;
            int rowOut = y * w;

            if (y0 < 0 || y1 >= h)
            {
                Array.Clear(expanded, rowOut * 4, w * 4);
                continue;
            }
            int r0 = y0 * w;
            int r1 = y1 * w;

            for (int x = 0; x < w; x++)
            {
                float sx = cx + (x - cx) * invGrow;
                int x0 = (int)MathF.Floor(sx);
                int oi = (rowOut + x) * 4;
                if (x0 < 0 || x0 + 1 >= w)
                {
                    expanded[oi] = expanded[oi + 1] = expanded[oi + 2] = expanded[oi + 3] = 0f;
                    continue;
                }
                float fx = sx - x0;
                float omx = 1f - fx;
                float omy = 1f - fy;
                float w00 = omx * omy;
                float w10 = fx * omy;
                float w01 = omx * fy;
                float w11 = fx * fy;

                int i00 = (r0 + x0) * 4;
                int i10 = i00 + 4;
                int i01 = (r1 + x0) * 4;
                int i11 = i01 + 4;

                expanded[oi]     = orig[i00]     * w00 + orig[i10]     * w10 + orig[i01]     * w01 + orig[i11]     * w11;
                expanded[oi + 1] = orig[i00 + 1] * w00 + orig[i10 + 1] * w10 + orig[i01 + 1] * w01 + orig[i11 + 1] * w11;
                expanded[oi + 2] = orig[i00 + 2] * w00 + orig[i10 + 2] * w10 + orig[i01 + 2] * w01 + orig[i11 + 2] * w11;
                expanded[oi + 3] = orig[i00 + 3] * w00 + orig[i10 + 3] * w10 + orig[i01 + 3] * w01 + orig[i11 + 3] * w11;
            }
        }

        float blurR = p * 5.6f * _scale;
        float[] blurSrc = expanded;
        if (blurR >= 0.65f)
        {
            int r1 = Math.Max(1, (int)MathF.Round(blurR * 0.65f));
            int r2 = Math.Max(1, (int)MathF.Round(blurR * 0.55f));
            SeparableBoxBlurPass(expanded, tmp, blurred, w, h, r1);
            SeparableBoxBlurPass(blurred, tmp, blurred, w, h, r2);
            blurSrc = blurred;
        }

        float blurBlend = EbruNoise.Smoothstep(0.05f, 0.85f, p) * 0.78f;
        float coreKeep = 1f - blurBlend;
        float globalAlpha = 1f - EbruNoise.EaseInOutSine(p);
        int total = w * h * 4;

        for (int i = 0; i < total; i += 4)
        {
            float pa = (expanded[i + 3] * coreKeep + blurSrc[i + 3] * blurBlend) * globalAlpha;
            if (pa < 0.8f)
            {
                _outRgba[i] = _outRgba[i + 1] = _outRgba[i + 2] = _outRgba[i + 3] = 0;
                continue;
            }
            float pr = (expanded[i]     * coreKeep + blurSrc[i]     * blurBlend) * globalAlpha;
            float pg = (expanded[i + 1] * coreKeep + blurSrc[i + 1] * blurBlend) * globalAlpha;
            float pb = (expanded[i + 2] * coreKeep + blurSrc[i + 2] * blurBlend) * globalAlpha;
            float invA = 255f / pa;
            _outRgba[i]     = (byte)(int)EbruNoise.Clamp(pr * invA, 0f, 255f);
            _outRgba[i + 1] = (byte)(int)EbruNoise.Clamp(pg * invA, 0f, 255f);
            _outRgba[i + 2] = (byte)(int)EbruNoise.Clamp(pb * invA, 0f, 255f);
            _outRgba[i + 3] = (byte)(int)EbruNoise.Clamp(pa, 0f, 255f);
        }
    }

    private void StepInvalid(float p, float dtNorm, float turbMult)
    {
        int w = _simW;
        int h = _simH;
        const int step = VelGridStep;
        int vw = _velW;
        int vh = _velH;

        float surge = (1.65f - 0.65f * p) * turbMult * dtNorm * MathF.Max(0.75f, _scale);
        float phase = p * 2.2f + _noiseSeed;
        const float eps = 0.045f;
        float curlFreq = 0.026f / MathF.Max(0.6f, _scale);
        float curlAmp = 5.4f * surge;
        int vCount = _vortices.Count;

        for (int gy = 0; gy < vh; gy++)
        {
            float py = gy * step;
            int rowOffset = gy * vw;
            for (int gx = 0; gx < vw; gx++)
            {
                float px = gx * step;
                float nx = px * curlFreq + phase * 0.45f;
                float ny = py * curlFreq - phase * 0.35f;
                float dPsiDy = (EbruNoise.Fbm2(nx, ny + eps) - EbruNoise.Fbm2(nx, ny - eps)) / (2f * eps);
                float dPsiDx = (EbruNoise.Fbm2(nx + eps, ny) - EbruNoise.Fbm2(nx - eps, ny)) / (2f * eps);

                float vx = dPsiDy * curlAmp;
                float vy = -dPsiDx * curlAmp;

                for (int k = 0; k < vCount; k++)
                {
                    var vt = _vortices[k];
                    float dx = px - vt.X;
                    float dy = py - vt.Y;
                    float d2 = dx * dx + dy * dy + 16f;
                    float r2 = vt.Radius * vt.Radius;
                    float falloff = MathF.Exp(-d2 / (2f * r2));
                    if (falloff > 0.015f)
                    {
                        float invD = 1f / MathF.Sqrt(d2);
                        float swirl = vt.Strength * vt.Sign * falloff * surge;
                        float burst = vt.Burst * falloff * (1f - p * 0.65f) * surge;
                        vx += (-dy * invD) * swirl + (dx * invD) * burst;
                        vy += (dx * invD) * swirl + (dy * invD) * burst;
                    }
                }

                _velX[rowOffset + gx] = vx;
                _velY[rowOffset + gx] = vy;
            }
        }

        float[] src = _bufA;
        float[] dst = _bufB;
        const float invStep = 1f / step;

        float frameDecay = MathF.Pow(0.955f - p * 0.055f, dtNorm);
        float endFade = p > 0.58f ? 1f - EbruNoise.Smoothstep(0.58f, 1.0f, p) : 1.0f;

        for (int y = 0; y < h; y++)
        {
            float fyG = y * invStep;
            int gy0 = (int)fyG;
            int gy1 = gy0 + 1;
            float tyG = fyG - gy0;
            int gRow0 = gy0 * vw;
            int gRow1 = gy1 * vw;
            int rowOff = y * w;

            for (int x = 0; x < w; x++)
            {
                float fxG = x * invStep;
                int gx0 = (int)fxG;
                float txG = fxG - gx0;

                int g00 = gRow0 + gx0;
                int g10 = g00 + 1;
                int g01 = gRow1 + gx0;
                int g11 = g01 + 1;
                float omxG = 1f - txG;
                float omyG = 1f - tyG;

                float vx = (_velX[g00] * omxG + _velX[g10] * txG) * omyG +
                           (_velX[g01] * omxG + _velX[g11] * txG) * tyG;
                float vy = (_velY[g00] * omxG + _velY[g10] * txG) * omyG +
                           (_velY[g01] * omxG + _velY[g11] * txG) * tyG;

                float sx = x - vx;
                float sy = y - vy;
                int oi = (rowOff + x) * 4;

                if (sx < 0f || sy < 0f || sx >= w - 1 || sy >= h - 1)
                {
                    dst[oi] = dst[oi + 1] = dst[oi + 2] = dst[oi + 3] = 0f;
                    _outRgba[oi] = _outRgba[oi + 1] = _outRgba[oi + 2] = _outRgba[oi + 3] = 0;
                    continue;
                }

                int x0 = (int)sx;
                int y0 = (int)sy;
                float fx = sx - x0;
                float fy = sy - y0;
                float omx = 1f - fx;
                float omy = 1f - fy;
                float w00 = omx * omy;
                float w10 = fx * omy;
                float w01 = omx * fy;
                float w11 = fx * fy;

                int i00 = (y0 * w + x0) * 4;
                int i10 = i00 + 4;
                int i01 = i00 + w * 4;
                int i11 = i01 + 4;

                float sa = src[i00 + 3] * w00 + src[i10 + 3] * w10 + src[i01 + 3] * w01 + src[i11 + 3] * w11;
                if (sa < 0.7f)
                {
                    dst[oi] = dst[oi + 1] = dst[oi + 2] = dst[oi + 3] = 0f;
                    _outRgba[oi] = _outRgba[oi + 1] = _outRgba[oi + 2] = _outRgba[oi + 3] = 0;
                    continue;
                }

                float sr = src[i00]     * w00 + src[i10]     * w10 + src[i01]     * w01 + src[i11]     * w11;
                float sg = src[i00 + 1] * w00 + src[i10 + 1] * w10 + src[i01 + 1] * w01 + src[i11 + 1] * w11;
                float sb = src[i00 + 2] * w00 + src[i10 + 2] * w10 + src[i01 + 2] * w01 + src[i11 + 2] * w11;

                float speedSq = vx * vx + vy * vy;
                float shearThin = EbruNoise.Clamp(1f - speedSq * 0.0022f, 0.84f, 1.0f) * frameDecay;

                float desat = EbruNoise.Clamp(speedSq * 0.003f, 0f, 0.08f);
                float lum = sr * 0.299f + sg * 0.587f + sb * 0.114f;
                sr = (sr + (lum - sr) * desat) * shearThin;
                sg = (sg + (lum - sg) * desat) * shearThin;
                sb = (sb + (lum - sb) * desat) * shearThin;
                float na = sa * shearThin;

                dst[oi]     = sr;
                dst[oi + 1] = sg;
                dst[oi + 2] = sb;
                dst[oi + 3] = na;

                float dispA = na * endFade;
                if (dispA < 0.7f)
                {
                    _outRgba[oi] = _outRgba[oi + 1] = _outRgba[oi + 2] = _outRgba[oi + 3] = 0;
                }
                else
                {
                    float invA = 255f / na;
                    _outRgba[oi]     = (byte)(int)EbruNoise.Clamp(sr * invA, 0f, 255f);
                    _outRgba[oi + 1] = (byte)(int)EbruNoise.Clamp(sg * invA, 0f, 255f);
                    _outRgba[oi + 2] = (byte)(int)EbruNoise.Clamp(sb * invA, 0f, 255f);
                    _outRgba[oi + 3] = (byte)(int)EbruNoise.Clamp(dispA, 0f, 255f);
                }
            }
        }

        _bufA = dst;
        _bufB = src;
    }

    private static void SeparableBoxBlurPass(float[] src, float[] tmp, float[] dst, int w, int h, int radius)
    {
        int r = Math.Max(1, radius);
        float inv = 1f / (2 * r + 1);

        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            int first = row * 4;
            float sr = src[first] * (r + 1);
            float sg = src[first + 1] * (r + 1);
            float sb = src[first + 2] * (r + 1);
            float sa = src[first + 3] * (r + 1);
            for (int i = 1; i <= r; i++)
            {
                int idx = (row + Math.Min(i, w - 1)) * 4;
                sr += src[idx];
                sg += src[idx + 1];
                sb += src[idx + 2];
                sa += src[idx + 3];
            }
            for (int x = 0; x < w; x++)
            {
                int outIdx = (row + x) * 4;
                tmp[outIdx] = sr * inv;
                tmp[outIdx + 1] = sg * inv;
                tmp[outIdx + 2] = sb * inv;
                tmp[outIdx + 3] = sa * inv;

                int addX = Math.Min(x + r + 1, w - 1);
                int remX = Math.Max(x - r, 0);
                int iAdd = (row + addX) * 4;
                int iRem = (row + remX) * 4;
                sr += src[iAdd] - src[iRem];
                sg += src[iAdd + 1] - src[iRem + 1];
                sb += src[iAdd + 2] - src[iRem + 2];
                sa += src[iAdd + 3] - src[iRem + 3];
            }
        }

        for (int x = 0; x < w; x++)
        {
            int first = x * 4;
            float sr = tmp[first] * (r + 1);
            float sg = tmp[first + 1] * (r + 1);
            float sb = tmp[first + 2] * (r + 1);
            float sa = tmp[first + 3] * (r + 1);
            for (int i = 1; i <= r; i++)
            {
                int idx = (Math.Min(i, h - 1) * w + x) * 4;
                sr += tmp[idx];
                sg += tmp[idx + 1];
                sb += tmp[idx + 2];
                sa += tmp[idx + 3];
            }
            for (int y = 0; y < h; y++)
            {
                int outIdx = (y * w + x) * 4;
                dst[outIdx] = sr * inv;
                dst[outIdx + 1] = sg * inv;
                dst[outIdx + 2] = sb * inv;
                dst[outIdx + 3] = sa * inv;

                int addY = Math.Min(y + r + 1, h - 1);
                int remY = Math.Max(y - r, 0);
                int iAdd = (addY * w + x) * 4;
                int iRem = (remY * w + x) * 4;
                sr += tmp[iAdd] - tmp[iRem];
                sg += tmp[iAdd + 1] - tmp[iRem + 1];
                sb += tmp[iAdd + 2] - tmp[iRem + 2];
                sa += tmp[iAdd + 3] - tmp[iRem + 3];
            }
        }
    }
}
