#nullable enable
using System;
using System.Collections.Generic;

namespace CustomTouchpad;

public sealed class EbruGestureEngine
{
    public const int CanvasWidth = 420;
    public const int CanvasHeight = 252;
    private const float CanvasMargin = 24f;
    private const int BloomCap = 128;
    private const int DropletCap = 32;
    private const float MaxBrushWidth = 13f;
    private const float MinBrushWidth = 3.5f;

    private struct BloomNode
    {
        public bool Active;
        public float X, Y, R;
        public long BirthMs;
        public EbruPigment PA, PB;
        public float SeedX, SeedY;
        public int MaskIdx;
    }

    private struct DropletNode
    {
        public bool Active;
        public float X, Y, Vx, Vy, R;
        public long BirthMs;
    }

    private readonly Random _rng = new();
    private string _lastPairKey = "";
    private readonly BloomNode[] _bloomRing = new BloomNode[BloomCap];
    private int _bloomHead;
    private readonly DropletNode[] _droplets = new DropletNode[DropletCap];
    private int _dropletHead;
    private readonly List<float> _spineSeeds = new(64);
    private readonly EbruClimaxSimulator _climax = new(260);

    private EbruPigment _pigmentA = EbruPigments.All[0];
    private EbruPigment _pigmentB = EbruPigments.All[3];
    private float _seedX = 1.7f, _seedY = 3.1f;

    private float _lastRawX, _lastRawY;
    private long _lastRawMs;
    private float _prevMidX, _prevMidY, _prevCtrlX, _prevCtrlY;
    private float _smoothVel, _currentWidth, _strokeArcLen, _totalArcLen;
    private float _lastDirX = 1f, _lastDirY;
    private bool _hasDir;
    private long _lastSplatterMs;
    private int _stampStepCounter;

    private int _totalX0 = int.MaxValue, _totalY0 = int.MaxValue, _totalX1 = -1, _totalY1 = -1;
    private int _dirtyX0 = int.MaxValue, _dirtyY0 = int.MaxValue, _dirtyX1 = -1, _dirtyY1 = -1;

    public byte[] Pixels { get; } = new byte[CanvasWidth * CanvasHeight * 4];
    public bool IsDrawing { get; private set; }
    public bool HasContent { get; private set; }
    public bool IsClimaxActive => _climax.Active;
    public bool IsActive => IsDrawing || HasContent || _climax.Active;
    public EbruPigment PigmentA => _pigmentA;
    public EbruPigment PigmentB => _pigmentB;

    public static (float X, float Y) MapTouchpadPoint(PointF2D padPoint)
    {
        float x = CanvasMargin + EbruNoise.Clamp(padPoint.X / TouchContactEngine.Width, 0f, 1f) * (CanvasWidth - CanvasMargin * 2f);
        float y = CanvasMargin + EbruNoise.Clamp(padPoint.Y / TouchContactEngine.Height, 0f, 1f) * (CanvasHeight - CanvasMargin * 2f);
        return (x, y);
    }

    public void BeginStroke(float x, float y, long nowMs, bool isContinuation)
    {
        if (_climax.Active || (!isContinuation && HasContent)) ClearAll();

        if (!HasContent || !isContinuation)
        {
            var pair = EbruPigments.PickHarmonicPair(_rng, ref _lastPairKey);
            _pigmentA = pair.A;
            _pigmentB = pair.B;
            _seedX = (float)(_rng.NextDouble() * 90.0 + 5.0);
            _seedY = (float)(_rng.NextDouble() * 90.0 + 5.0);
            _totalArcLen = 0f;
            _spineSeeds.Clear();
        }
        else
        {
            var nextPair = EbruPigments.PickHarmonicPair(_rng, ref _lastPairKey, _pigmentA.Id);
            _pigmentB = nextPair.B;
        }

        IsDrawing = true;
        HasContent = true;
        _lastRawX = x;
        _lastRawY = y;
        _lastRawMs = nowMs;
        _prevMidX = x;
        _prevMidY = y;
        _prevCtrlX = x;
        _prevCtrlY = y;
        _smoothVel = 0f;
        _currentWidth = MaxBrushWidth * 0.62f;
        _strokeArcLen = 0f;
        _hasDir = false;
        _stampStepCounter = 0;
        _spineSeeds.Add(x);
        _spineSeeds.Add(y);

        float initR = _currentWidth * 0.56f;
        StampPixelMask(x, y, initR, EbruBrushMasks.CoreMasks[0], 0.90f, dstOver: false, _pigmentA, _pigmentB, _seedX, _seedY, -0.06f);
        SpawnBloom(x, y, initR * 1.15f, nowMs);
    }

    public void MoveTo(float x, float y, long nowMs)
    {
        if (!IsDrawing) return;
        float dx = x - _lastRawX;
        float dy = y - _lastRawY;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist < 2.2f) return;

        long dt = Math.Max(4L, nowMs - _lastRawMs);
        float rawVel = dist / dt;
        _smoothVel = 0.28f * rawVel + 0.72f * _smoothVel;

        float dirX = dx / dist;
        float dirY = dy / dist;
        if (_hasDir)
        {
            float dot = EbruNoise.Clamp(_lastDirX * dirX + _lastDirY * dirY, -1f, 1f);
            float turnAngle = MathF.Acos(dot);
            if (turnAngle > 0.62f && _smoothVel > 0.45f && nowMs - _lastSplatterMs > 75)
            {
                _lastSplatterMs = nowMs;
                SpawnDroplet(_lastRawX, _lastRawY, _lastDirX, _lastDirY, nowMs);
                if (_rng.NextDouble() > 0.45)
                    SpawnDroplet(_lastRawX, _lastRawY, _lastDirX, _lastDirY, nowMs);
            }
        }
        _lastDirX = dirX;
        _lastDirY = dirY;
        _hasDir = true;

        float u = EbruNoise.Clamp((_smoothVel - 0.12f) / (1.85f - 0.12f), 0f, 1f);
        float targetW = MinBrushWidth + (MaxBrushWidth - MinBrushWidth) * MathF.Pow(1f - u, 0.75f);

        float midX = (_lastRawX + x) * 0.5f;
        float midY = (_lastRawY + y) * 0.5f;
        float segLen = MathF.Sqrt((midX - _prevMidX) * (midX - _prevMidX) + (midY - _prevMidY) * (midY - _prevMidY));
        float stepDist = MathF.Max(1.6f, _currentWidth * 0.21f);
        int steps = Math.Max(1, (int)MathF.Ceiling(segLen / stepDist));

        float p0x = _prevMidX, p0y = _prevMidY;
        float cpx = _prevCtrlX, cpy = _prevCtrlY;

        for (int s = 1; s <= steps; s++)
        {
            float t = (float)s / steps;
            float omt = 1f - t;
            float px = omt * omt * p0x + 2f * omt * t * cpx + t * t * midX;
            float py = omt * omt * p0y + 2f * omt * t * cpy + t * t * midY;

            float maxDelta = 0.15f * stepDist;
            float diffW = targetW - _currentWidth;
            _currentWidth += EbruNoise.Clamp(diffW, -maxDelta, maxDelta);

            _strokeArcLen += stepDist;
            _totalArcLen += stepDist;

            float entryTaper = _strokeArcLen < 16f ? 0.52f + 0.48f * (_strokeArcLen / 16f) : 1.0f;
            float r = _currentWidth * 0.5f * entryTaper;

            float flowBias = EbruNoise.Clamp((_strokeArcLen / 460f) * 0.28f - 0.12f, -0.14f, 0.18f);
            int maskIdx = (_stampStepCounter * 3) & 7;
            StampPixelMask(px, py, r, EbruBrushMasks.CoreMasks[maskIdx], 0.84f, dstOver: false, _pigmentA, _pigmentB, _seedX, _seedY, flowBias);

            _stampStepCounter++;
            if ((_stampStepCounter & 3) == 0)
                SpawnBloom(px, py, r * 1.12f, nowMs);
            if (_stampStepCounter % 14 == 0 && _spineSeeds.Count < 48)
            {
                _spineSeeds.Add(px);
                _spineSeeds.Add(py);
            }
        }

        _prevMidX = midX;
        _prevMidY = midY;
        _prevCtrlX = x;
        _prevCtrlY = y;
        _lastRawX = x;
        _lastRawY = y;
        _lastRawMs = nowMs;
    }

    public void EndStroke(long nowMs)
    {
        if (!IsDrawing) return;
        IsDrawing = false;

        if (_hasDir && _smoothVel > 0.25f)
        {
            float tailLen = EbruNoise.Clamp(_smoothVel * 14f, 6f, 18f);
            int steps = Math.Max(2, (int)MathF.Ceiling(tailLen / 2.2f));
            float r = _currentWidth * 0.46f;
            for (int s = 1; s <= steps; s++)
            {
                float t = (float)s / steps;
                float px = _lastRawX + _lastDirX * tailLen * t;
                float py = _lastRawY + _lastDirY * tailLen * t;
                StampPixelMask(px, py, r * (1f - t * 0.72f), EbruBrushMasks.CoreMasks[s & 7], 0.72f * (1f - t * 0.4f), dstOver: false, _pigmentA, _pigmentB, _seedX, _seedY, 0.12f);
            }
        }

        _spineSeeds.Add(_lastRawX);
        _spineSeeds.Add(_lastRawY);
        _lastRawMs = nowMs;
    }

    public void TriggerClimax(bool valid, long nowMs)
    {
        if (!HasContent || _climax.Active) return;
        IsDrawing = false;

        if (_totalX1 <= _totalX0 || _totalY1 <= _totalY0)
        {
            ClearAll();
            return;
        }

        int bx = _totalX0;
        int by = _totalY0;
        int bw = _totalX1 - bx;
        int bh = _totalY1 - by;
        int duration = valid ? 880 : 660;

        bool ok = _climax.Start(Pixels, CanvasWidth, CanvasHeight, bx, by, bw, bh, valid, duration, nowMs, _rng, _spineSeeds);
        if (!ok)
        {
            ClearAll();
            return;
        }

        ClearPixelRect(bx - 48, by - 48, _totalX1 + 48, _totalY1 + 48);
        for (int i = 0; i < BloomCap; i++) _bloomRing[i].Active = false;
        for (int i = 0; i < DropletCap; i++) _droplets[i].Active = false;
        ExpandDirty(_climax.DstX, _climax.DstY, _climax.DstX + _climax.DstW, _climax.DstY + _climax.DstH);
    }

    public bool Tick(long nowMs, out int dirtyX0, out int dirtyY0, out int dirtyX1, out int dirtyY1)
    {
        if (!IsDrawing && HasContent && !_climax.Active && nowMs - _lastRawMs > 1200)
            TriggerClimax(false, nowMs);

        if (_climax.Active)
        {
            bool stillGoing = _climax.StepAndBlit(Pixels, CanvasWidth, CanvasHeight, nowMs, 1.0f);
            dirtyX0 = _climax.DstX;
            dirtyY0 = _climax.DstY;
            dirtyX1 = _climax.DstX + _climax.DstW;
            dirtyY1 = _climax.DstY + _climax.DstH;
            ResetFrameDirty();
            if (!stillGoing)
            {
                ClearAll();
                return false;
            }
            return true;
        }

        for (int i = 0; i < BloomCap; i++)
        {
            ref var b = ref _bloomRing[i];
            if (!b.Active) continue;
            long age = nowMs - b.BirthMs;
            if (age > 210)
            {
                b.Active = false;
                continue;
            }
            float p = age / 210f;
            float curR = b.R * (1.0f + 0.52f * EbruNoise.EaseOutCubic(p));
            float alpha = 0.075f * (1f - p);
            StampPixelMask(b.X, b.Y, curR, EbruBrushMasks.HaloMasks[b.MaskIdx], alpha, dstOver: true, b.PA, b.PB, b.SeedX, b.SeedY, 0.04f);
        }

        for (int i = 0; i < DropletCap; i++)
        {
            ref var d = ref _droplets[i];
            if (!d.Active) continue;
            long age = nowMs - d.BirthMs;
            if (age > 95)
            {
                d.Active = false;
                continue;
            }
            d.X += d.Vx;
            d.Y += d.Vy;
            d.Vx *= 0.86f;
            d.Vy *= 0.86f;
            if (age > 62)
            {
                StampPixelMask(d.X, d.Y, d.R, EbruBrushMasks.CoreMasks[i & 7], 0.82f, dstOver: false, _pigmentA, _pigmentB, _seedX, _seedY, 0.1f);
                d.Active = false;
            }
        }

        dirtyX0 = _dirtyX0;
        dirtyY0 = _dirtyY0;
        dirtyX1 = _dirtyX1;
        dirtyY1 = _dirtyY1;
        ResetFrameDirty();
        return IsDrawing || HasContent;
    }

    public void ClearAll()
    {
        if (_totalX1 > _totalX0 && _totalY1 > _totalY0)
            ClearPixelRect(_totalX0 - 48, _totalY0 - 48, _totalX1 + 48, _totalY1 + 48);
        else
            Array.Clear(Pixels, 0, Pixels.Length);

        IsDrawing = false;
        HasContent = false;
        _climax.Stop();
        _totalArcLen = 0f;
        _spineSeeds.Clear();
        _totalX0 = int.MaxValue;
        _totalY0 = int.MaxValue;
        _totalX1 = -1;
        _totalY1 = -1;
        ResetFrameDirty();
        for (int i = 0; i < BloomCap; i++) _bloomRing[i].Active = false;
        for (int i = 0; i < DropletCap; i++) _droplets[i].Active = false;
    }

    private void ClearPixelRect(int rx0, int ry0, int rx1, int ry1)
    {
        int x0 = Math.Clamp(rx0, 0, CanvasWidth);
        int y0 = Math.Clamp(ry0, 0, CanvasHeight);
        int x1 = Math.Clamp(rx1, 0, CanvasWidth);
        int y1 = Math.Clamp(ry1, 0, CanvasHeight);
        if (x1 <= x0 || y1 <= y0) return;
        int span = (x1 - x0) * 4;
        for (int y = y0; y < y1; y++)
            Array.Clear(Pixels, (y * CanvasWidth + x0) * 4, span);
    }

    private void ResetFrameDirty()
    {
        _dirtyX0 = int.MaxValue;
        _dirtyY0 = int.MaxValue;
        _dirtyX1 = -1;
        _dirtyY1 = -1;
    }

    private void ExpandDirty(int x0, int y0, int x1, int y1)
    {
        int cx0 = Math.Clamp(x0, 0, CanvasWidth - 1);
        int cy0 = Math.Clamp(y0, 0, CanvasHeight - 1);
        int cx1 = Math.Clamp(x1, 0, CanvasWidth);
        int cy1 = Math.Clamp(y1, 0, CanvasHeight);
        if (cx1 <= cx0 || cy1 <= cy0) return;

        if (cx0 < _dirtyX0) _dirtyX0 = cx0;
        if (cy0 < _dirtyY0) _dirtyY0 = cy0;
        if (cx1 > _dirtyX1) _dirtyX1 = cx1;
        if (cy1 > _dirtyY1) _dirtyY1 = cy1;

        if (cx0 < _totalX0) _totalX0 = cx0;
        if (cy0 < _totalY0) _totalY0 = cy0;
        if (cx1 > _totalX1) _totalX1 = cx1;
        if (cy1 > _totalY1) _totalY1 = cy1;
    }

    private void SpawnBloom(float x, float y, float radius, long nowMs)
    {
        ref var node = ref _bloomRing[_bloomHead];
        _bloomHead = (_bloomHead + 1) % BloomCap;
        node.Active = true;
        node.X = x;
        node.Y = y;
        node.R = radius;
        node.BirthMs = nowMs;
        node.PA = _pigmentA;
        node.PB = _pigmentB;
        node.SeedX = _seedX;
        node.SeedY = _seedY;
        node.MaskIdx = _rng.Next(EbruBrushMasks.HaloMasks.Length);
    }

    private void SpawnDroplet(float x, float y, float dirX, float dirY, long nowMs)
    {
        ref var d = ref _droplets[_dropletHead];
        _dropletHead = (_dropletHead + 1) % DropletCap;
        float spread = (float)((_rng.NextDouble() - 0.5) * 0.55);
        float cos = MathF.Cos(spread);
        float sin = MathF.Sin(spread);
        float spd = (float)(2.2 + _rng.NextDouble() * 2.8);
        d.Active = true;
        d.X = x + dirX * 5f;
        d.Y = y + dirY * 5f;
        d.Vx = (dirX * cos - dirY * sin) * spd;
        d.Vy = (dirX * sin + dirY * cos) * spd;
        d.R = (float)(1.6 + _rng.NextDouble() * 2.2);
        d.BirthMs = nowMs;
    }

    private void StampPixelMask(
        float cx,
        float cy,
        float radius,
        byte[] mask,
        float opacity,
        bool dstOver,
        EbruPigment pA,
        EbruPigment pB,
        float seedX,
        float seedY,
        float bias)
    {
        if (radius < 0.7f) return;
        int rCeil = (int)MathF.Ceiling(radius) + 1;
        int x0 = Math.Max(0, (int)MathF.Floor(cx - rCeil));
        int y0 = Math.Max(0, (int)MathF.Floor(cy - rCeil));
        int x1 = Math.Min(CanvasWidth, (int)MathF.Ceiling(cx + rCeil));
        int y1 = Math.Min(CanvasHeight, (int)MathF.Ceiling(cy + rCeil));
        if (x1 <= x0 || y1 <= y0) return;

        const int maskSize = EbruBrushMasks.MaskSize;
        float invDia = maskSize / (radius * 2f);
        const float halfMask = maskSize * 0.5f;
        float invR = 1f / MathF.Max(1f, radius);

        for (int py = y0; py < y1; py++)
        {
            float dy = py - cy;
            int my = (int)(dy * invDia + halfMask);
            if ((uint)my >= (uint)maskSize) continue;
            int mRow = my * maskSize;
            int pRow = py * CanvasWidth;

            for (int px = x0; px < x1; px++)
            {
                float dx = px - cx;
                int mx = (int)(dx * invDia + halfMask);
                if ((uint)mx >= (uint)maskSize) continue;

                byte mVal = mask[mRow + mx];
                if (mVal < 6) continue;

                float sa = (mVal / 255f) * opacity;
                if (sa < 0.008f) continue;

                float distNorm = MathF.Min(1f, MathF.Sqrt(dx * dx + dy * dy) * invR);
                EbruNoise.SampleMarbledRgb(px, py, pA, pB, seedX, seedY, 0.022f, bias, distNorm, out byte rr, out byte gg, out byte bb);

                int idx = (pRow + px) * 4;
                float da = Pixels[idx + 3] / 255f;

                if (dstOver)
                {
                    float rem = 1f - da;
                    if (rem < 0.02f) continue;
                    float contrib = sa * rem;
                    float outA = da + contrib;
                    float invOutA = 1f / outA;
                    Pixels[idx]     = (byte)(int)((Pixels[idx]     * da + rr * contrib) * invOutA);
                    Pixels[idx + 1] = (byte)(int)((Pixels[idx + 1] * da + gg * contrib) * invOutA);
                    Pixels[idx + 2] = (byte)(int)((Pixels[idx + 2] * da + bb * contrib) * invOutA);
                    Pixels[idx + 3] = (byte)Math.Min(255, (int)(outA * 255f));
                }
                else
                {
                    float invSa = 1f - sa;
                    float outA = sa + da * invSa;
                    if (outA < 0.004f) continue;
                    float invOutA = 1f / outA;
                    Pixels[idx]     = (byte)(int)((rr * sa + Pixels[idx]     * da * invSa) * invOutA);
                    Pixels[idx + 1] = (byte)(int)((gg * sa + Pixels[idx + 1] * da * invSa) * invOutA);
                    Pixels[idx + 2] = (byte)(int)((bb * sa + Pixels[idx + 2] * da * invSa) * invOutA);
                    Pixels[idx + 3] = (byte)Math.Min(255, (int)(outA * 255f));
                }
            }
        }

        ExpandDirty(x0, y0, x1, y1);
    }
}
