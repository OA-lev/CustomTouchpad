#nullable enable
using System;
using System.Collections.Generic;

namespace CustomTouchpad;

public sealed class EbruTapEngine
{
    public const int Size = 340;
    private const int BufferLen = Size * Size * 4;

    private readonly struct Satellite
    {
        public readonly float X0, Y0, Dx, Dy, Ux, Uy, R, Delay, FlightDur;
        public readonly bool UseB;
        public Satellite(float x0, float y0, float dx, float dy, float ux, float uy, float r, bool useB, float delay, float flightDur)
        {
            X0 = x0; Y0 = y0; Dx = dx; Dy = dy; Ux = ux; Uy = uy; R = r; UseB = useB; Delay = delay; FlightDur = flightDur;
        }
    }

    private sealed class ActiveDrop
    {
        public float Cx, Cy, TargetR, PushMaxR, SeedX, SeedY, LobePhase, SwirlDir;
        public bool HasPrior;
        public EbruPigment PA = EbruPigments.All[0];
        public EbruPigment PB = EbruPigments.All[3];
        public long BirthMs;
        public int DurationMs = 240;
        public Satellite[] Satellites = Array.Empty<Satellite>();
    }

    private sealed class RippleRing
    {
        public float Cx, Cy, StartR, EndR, Phase;
        public long BirthMs;
        public int DurationMs = 280;
        public byte RCol, GCol, BCol;
    }

    private readonly Random _rng = new();
    private string _lastPairKey = "";
    private readonly byte[] _settledBuf = new byte[BufferLen];
    private readonly byte[] _prePushBuf = new byte[BufferLen];
    private readonly byte[] _renderBuf = new byte[BufferLen];
    private readonly byte[] _displayBuf = new byte[BufferLen];
    private readonly List<RippleRing> _ripples = new(4);
    private readonly EbruClimaxSimulator _climax = new(Size);

    private ActiveDrop? _activeDrop;
    private long _driftStartMs;
    private float _driftPhase;
    private long _autoSettleAtMs = -1;
    private bool _autoSettleValid = true;
    private int _boundX0 = int.MaxValue, _boundY0 = int.MaxValue, _boundX1 = -1, _boundY1 = -1;

    public byte[] DisplayPixels => _displayBuf;
    public int TapCount { get; private set; }
    public bool HasContent { get; private set; }
    public bool IsClimaxActive => _climax.Active;
    public bool IsActive => HasContent || _activeDrop != null || _ripples.Count > 0 || _climax.Active;

    public void ClearAll()
    {
        Array.Clear(_settledBuf, 0, BufferLen);
        Array.Clear(_prePushBuf, 0, BufferLen);
        Array.Clear(_renderBuf, 0, BufferLen);
        Array.Clear(_displayBuf, 0, BufferLen);
        TapCount = 0;
        HasContent = false;
        _activeDrop = null;
        _ripples.Clear();
        _climax.Stop();
        _autoSettleAtMs = -1;
        _boundX0 = int.MaxValue;
        _boundY0 = int.MaxValue;
        _boundX1 = -1;
        _boundY1 = -1;
    }

    public void TriggerTap(long nowMs, bool autoSettle = false, bool autoSettleValid = true, float radiusScale = 1f)
    {
        if (_climax.Active || (autoSettle && TapCount >= 3)) ClearAll();
        _autoSettleAtMs = autoSettle ? nowMs + 320 : -1;
        _autoSettleValid = autoSettleValid;

        if (_activeDrop != null)
        {
            float prevT = EbruNoise.Clamp((float)(nowMs - _activeDrop.BirthMs) / _activeDrop.DurationMs, 0.25f, 1f);
            BakeActiveDropAt(prevT);
        }

        bool hasPrior = HasContent;
        if (hasPrior)
            Array.Copy(_settledBuf, _prePushBuf, BufferLen);
        else
            Array.Clear(_prePushBuf, 0, BufferLen);

        TapCount++;
        HasContent = true;

        var (pA, pB) = EbruPigments.PickHarmonicPair(_rng, ref _lastPairKey);

        float scale = EbruNoise.Clamp(radiusScale, 0.75f, 1.8f);
        float margin = scale > 1.15f ? 110f : 92f;
        float angle = (float)(_rng.NextDouble() * Math.PI * 2.0);
        float offsetR = TapCount == 1 ? (float)(_rng.NextDouble() * 14.0) : (float)(24.0 + _rng.NextDouble() * 34.0);
        float cx = EbruNoise.Clamp(170f + MathF.Cos(angle) * offsetR, margin, Size - margin);
        float cy = EbruNoise.Clamp(170f + MathF.Sin(angle) * offsetR, margin, Size - margin);
        float baseR = EbruNoise.Clamp(44f - Math.Min(TapCount - 1, 3) * 4f + (float)((_rng.NextDouble() - 0.5) * 10.0), 28f, 52f);
        float targetR = EbruNoise.Clamp(baseR * scale, 28f, 82f);

        if (hasPrior && _boundX1 > _boundX0)
        {
            _boundX0 = Math.Max(0, _boundX0 - 34);
            _boundY0 = Math.Max(0, _boundY0 - 34);
            _boundX1 = Math.Min(Size, _boundX1 + 34);
            _boundY1 = Math.Min(Size, _boundY1 + 34);
        }

        int satCount = 6 + _rng.Next(4);
        var sats = new Satellite[satCount];
        for (int k = 0; k < satCount; k++)
        {
            float a = (float)(k / (double)satCount * Math.PI * 2.0 + (_rng.NextDouble() - 0.5) * 0.65);
            float ux = MathF.Cos(a);
            float uy = MathF.Sin(a);
            float startD = targetR * (0.22f + (float)_rng.NextDouble() * 0.22f);
            float endD = targetR * (1.16f + (float)_rng.NextDouble() * 0.62f);
            float x0 = cx + ux * startD;
            float y0 = cy + uy * startD;
            float x1 = EbruNoise.Clamp(cx + ux * endD, 12f, Size - 12f);
            float y1 = EbruNoise.Clamp(cy + uy * endD, 12f, Size - 12f);
            sats[k] = new Satellite(
                x0, y0, x1 - x0, y1 - y0, ux, uy,
                (float)((2.0 + _rng.NextDouble() * 3.8) * MathF.Sqrt(scale)),
                k % 2 == 1,
                (float)(_rng.NextDouble() * 0.14),
                (float)(0.62 + _rng.NextDouble() * 0.24));
        }

        float lobePhase = (float)(_rng.NextDouble() * Math.PI * 2.0);
        _activeDrop = new ActiveDrop
        {
            Cx = cx,
            Cy = cy,
            TargetR = targetR,
            PushMaxR = targetR * 0.88f,
            HasPrior = hasPrior,
            PA = pA,
            PB = pB,
            SeedX = (float)(_rng.NextDouble() * 90.0 + 10.0),
            SeedY = (float)(_rng.NextDouble() * 90.0 + 10.0),
            LobePhase = lobePhase,
            SwirlDir = _rng.NextDouble() > 0.5 ? 1f : -1f,
            BirthMs = nowMs,
            DurationMs = 240,
            Satellites = sats
        };

        _ripples.Add(new RippleRing
        {
            Cx = cx,
            Cy = cy,
            StartR = targetR * 0.42f,
            EndR = targetR * 1.92f,
            Phase = lobePhase,
            BirthMs = nowMs,
            DurationMs = 280,
            RCol = (byte)((pA.Halo.R + pB.Halo.R) >> 1),
            GCol = (byte)((pA.Halo.G + pB.Halo.G) >> 1),
            BCol = (byte)((pA.Halo.B + pB.Halo.B) >> 1)
        });

        _driftStartMs = nowMs;
        _driftPhase = (float)(_rng.NextDouble() * Math.PI * 2.0);
    }

    public void TriggerClimax(bool valid, long nowMs)
    {
        _autoSettleAtMs = -1;
        if (!HasContent || _climax.Active) return;

        if (_activeDrop != null) BakeActiveDropAt(1.0f);
        _ripples.Clear();

        if (_boundX1 <= _boundX0 || _boundY1 <= _boundY0)
        {
            ClearAll();
            return;
        }

        int bx = Math.Max(0, _boundX0);
        int by = Math.Max(0, _boundY0);
        int bw = Math.Min(Size, _boundX1) - bx;
        int bh = Math.Min(Size, _boundY1) - by;
        int duration = valid ? 880 : 660;

        bool ok = _climax.Start(_settledBuf, Size, Size, bx, by, bw, bh, valid, duration, nowMs, _rng);
        if (!ok)
        {
            ClearAll();
            return;
        }

        Array.Clear(_settledBuf, 0, BufferLen);
        Array.Clear(_prePushBuf, 0, BufferLen);
        Array.Clear(_renderBuf, 0, BufferLen);
    }

    public bool Tick(long nowMs, out int dirtyX0, out int dirtyY0, out int dirtyX1, out int dirtyY1)
    {
        dirtyX0 = 0; dirtyY0 = 0; dirtyX1 = Size; dirtyY1 = Size;

        if (_autoSettleAtMs >= 0 && nowMs >= _autoSettleAtMs && !_climax.Active)
            TriggerClimax(_autoSettleValid, nowMs);
        else if (HasContent && _activeDrop == null && !_climax.Active && _autoSettleAtMs < 0 && nowMs - _driftStartMs > 1100)
            TriggerClimax(false, nowMs);

        if (_climax.Active)
        {
            _climax.ClearRegion(_displayBuf, Size, Size);
            bool stillGoing = _climax.StepAndBlit(_displayBuf, Size, Size, nowMs, 1.0f);
            if (!stillGoing)
            {
                ClearAll();
                return false;
            }
            return true;
        }

        if (_activeDrop != null)
        {
            var drop = _activeDrop;
            float t = EbruNoise.Clamp((float)(nowMs - drop.BirthMs) / drop.DurationMs, 0f, 1f);
            float scale = SpringImpactScale(t);

            if (drop.HasPrior)
                DisplaceFromSnapshot(_prePushBuf, _renderBuf, drop.Cx, drop.Cy, drop.PushMaxR * scale);
            else
                Array.Clear(_renderBuf, 0, BufferLen);

            CompositeActiveDrop(_renderBuf, drop, t);
            Array.Copy(_renderBuf, _displayBuf, BufferLen);
            DrawOrganicRipplesInto(_displayBuf, nowMs);

            if (t >= 1f)
            {
                Array.Copy(_renderBuf, _settledBuf, BufferLen);
                _activeDrop = null;
                _driftStartMs = nowMs;
            }
            return true;
        }

        if (HasContent)
        {
            RenderWithMicroDrift(nowMs);
            DrawOrganicRipplesInto(_displayBuf, nowMs);
            return true;
        }

        dirtyX0 = 0; dirtyY0 = 0; dirtyX1 = 0; dirtyY1 = 0;
        return false;
    }

    private void ExpandBounds(int x0, int y0, int x1, int y1)
    {
        int cx0 = Math.Clamp(x0, 0, Size - 1);
        int cy0 = Math.Clamp(y0, 0, Size - 1);
        int cx1 = Math.Clamp(x1, 0, Size);
        int cy1 = Math.Clamp(y1, 0, Size);
        if (cx0 < _boundX0) _boundX0 = cx0;
        if (cy0 < _boundY0) _boundY0 = cy0;
        if (cx1 > _boundX1) _boundX1 = cx1;
        if (cy1 > _boundY1) _boundY1 = cy1;
    }

    private static float SpringImpactScale(float t)
    {
        if (t <= 0f) return 0.16f;
        if (t >= 1f) return 1.0f;
        float damped = 1.0f - MathF.Exp(-5.4f * t) * MathF.Cos(t * 8.6f) * 0.84f;
        float tailLock = EbruNoise.Smoothstep(0.82f, 1.0f, t);
        return EbruNoise.Lerp(damped, 1.0f, tailLock);
    }

    private void BakeActiveDropAt(float t)
    {
        if (_activeDrop == null) return;
        var drop = _activeDrop;
        float scale = SpringImpactScale(t);
        if (drop.HasPrior)
            DisplaceFromSnapshot(_prePushBuf, _renderBuf, drop.Cx, drop.Cy, drop.PushMaxR * scale);
        else
            Array.Clear(_renderBuf, 0, BufferLen);

        CompositeActiveDrop(_renderBuf, drop, t);
        Array.Copy(_renderBuf, _settledBuf, BufferLen);
        _activeDrop = null;
    }

    private static void DisplaceFromSnapshot(byte[] src, byte[] dst, float cx, float cy, float pushR)
    {
        if (pushR < 1.2f)
        {
            Array.Copy(src, dst, BufferLen);
            return;
        }

        Array.Clear(dst, 0, BufferLen);
        float invTwoSigma2 = 1f / (2f * pushR * pushR * 1.45f);
        float maxInflu = pushR * 3.1f;
        float maxInflu2 = maxInflu * maxInflu;
        const float pushStrength = 0.26f;

        for (int y = 0; y < Size; y++)
        {
            float dy = y - cy;
            float dy2 = dy * dy;
            int rowOff = y * Size;

            for (int x = 0; x < Size; x++)
            {
                float dx = x - cx;
                float d2 = dx * dx + dy2;
                int oi = (rowOff + x) * 4;

                if (d2 > maxInflu2 || d2 < 0.01f)
                {
                    dst[oi]     = src[oi];
                    dst[oi + 1] = src[oi + 1];
                    dst[oi + 2] = src[oi + 2];
                    dst[oi + 3] = src[oi + 3];
                    continue;
                }

                float pull = pushStrength * MathF.Exp(-d2 * invTwoSigma2);
                float ratio = 1f - pull;
                float sx = cx + dx * ratio;
                float sy = cy + dy * ratio;

                if (sx < 0f || sy < 0f || sx >= Size - 1 || sy >= Size - 1) continue;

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

                int i00 = (y0 * Size + x0) * 4;
                int i10 = i00 + 4;
                int i01 = i00 + Size * 4;
                int i11 = i01 + 4;

                float a = src[i00 + 3] * w00 + src[i10 + 3] * w10 + src[i01 + 3] * w01 + src[i11 + 3] * w11;
                if (a < 2f) continue;

                dst[oi]     = (byte)(int)(src[i00]     * w00 + src[i10]     * w10 + src[i01]     * w01 + src[i11]     * w11);
                dst[oi + 1] = (byte)(int)(src[i00 + 1] * w00 + src[i10 + 1] * w10 + src[i01 + 1] * w01 + src[i11 + 1] * w11);
                dst[oi + 2] = (byte)(int)(src[i00 + 2] * w00 + src[i10 + 2] * w10 + src[i01 + 2] * w01 + src[i11 + 2] * w11);
                dst[oi + 3] = (byte)(int)a;
            }
        }
    }

    private void CompositeActiveDrop(byte[] dstBuf, ActiveDrop drop, float t)
    {
        float scale = SpringImpactScale(t);
        float cx = drop.Cx;
        float cy = drop.Cy;
        float baseR = drop.TargetR * scale;
        if (baseR < 1.5f) return;

        int pad = (int)MathF.Ceiling(baseR * 1.6f) + 5;
        int x0 = Math.Max(0, (int)MathF.Floor(cx - pad));
        int y0 = Math.Max(0, (int)MathF.Floor(cy - pad));
        int x1 = Math.Min(Size, (int)MathF.Ceiling(cx + pad));
        int y1 = Math.Min(Size, (int)MathF.Ceiling(cy + pad));
        ExpandBounds(x0, y0, x1, y1);

        float jiggleEnv = MathF.Pow(1f - t, 1.7f);
        float jiggleWave = MathF.Sin(t * 15.5f) * 0.11f * jiggleEnv;
        float phaseDrift = t * 0.55f;

        float flowInv = 1f / MathF.Max(0.28f, scale);
        float swirlAng = (1f - EbruNoise.EaseOutCubic(t)) * 0.42f * drop.SwirlDir;
        float cosS = MathF.Cos(swirlAng);
        float sinS = MathF.Sin(swirlAng);
        float impactSheen = MathF.Max(0f, 1f - t * 3.8f) * 0.24f;

        for (int py = y0; py < y1; py++)
        {
            float dy = py - cy;
            int rowOff = py * Size;
            for (int px = x0; px < x1; px++)
            {
                float dx = px - cx;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                float ang = MathF.Atan2(dy, dx);

                float lobe =
                    (0.21f + jiggleWave) * MathF.Sin(2f * ang + drop.LobePhase + phaseDrift) +
                    (0.15f - jiggleWave * 0.7f) * MathF.Cos(3f * ang - drop.LobePhase * 1.3f - phaseDrift * 1.2f) +
                    0.095f * MathF.Sin(5f * ang + drop.LobePhase * 0.7f + jiggleEnv * 1.1f) +
                    0.14f * (EbruNoise.Fbm2(px * 0.052f + drop.SeedX, py * 0.052f + drop.SeedY) - 0.5f);

                float effR = baseR * (1f + lobe);
                if (dist > effR) continue;

                float norm = dist / effR;
                float edgeSoft = norm > 0.76f ? 1f - EbruNoise.Smoothstep(0.76f, 1.0f, norm) : 1.0f;
                float sa = EbruNoise.Clamp(edgeSoft * 0.95f, 0f, 1f);
                if (sa < 0.02f) continue;

                float rdx = (dx * cosS - dy * sinS) * flowInv;
                float rdy = (dx * sinS + dy * cosS) * flowInv;
                EbruNoise.SampleMarbledRgb(cx + rdx, cy + rdy, drop.PA, drop.PB, drop.SeedX, drop.SeedY, 0.032f, 0.02f, norm, out byte rr, out byte gg, out byte bb);

                float rCol = rr, gCol = gg, bCol = bb;
                if (impactSheen > 0.01f)
                {
                    float centerGlow = (1f - norm) * impactSheen;
                    rCol = MathF.Min(255f, rCol + (245f - rCol) * centerGlow);
                    gCol = MathF.Min(255f, gCol + (238f - gCol) * centerGlow);
                    bCol = MathF.Min(255f, bCol + (224f - bCol) * centerGlow);
                }

                int oi = (rowOff + px) * 4;
                float da = dstBuf[oi + 3] / 255f;
                float invSa = 1f - sa;
                float outA = sa + da * invSa;
                float invOutA = 1f / outA;

                dstBuf[oi]     = (byte)(int)((rCol * sa + dstBuf[oi]     * da * invSa) * invOutA);
                dstBuf[oi + 1] = (byte)(int)((gCol * sa + dstBuf[oi + 1] * da * invSa) * invOutA);
                dstBuf[oi + 2] = (byte)(int)((bCol * sa + dstBuf[oi + 2] * da * invSa) * invOutA);
                dstBuf[oi + 3] = (byte)Math.Min(255, (int)(outA * 255f));
            }
        }

        float denom = 1f - MathF.Exp(-4.6f);
        for (int k = 0; k < drop.Satellites.Length; k++)
        {
            ref readonly var sat = ref drop.Satellites[k];
            float st = EbruNoise.Clamp((t - sat.Delay) / sat.FlightDur, 0f, 1f);
            if (st <= 0f) continue;

            float dragP = (1f - MathF.Exp(-4.6f * st)) / denom;
            float curX = EbruNoise.Clamp(sat.X0 + sat.Dx * dragP, 8f, Size - 8f);
            float curY = EbruNoise.Clamp(sat.Y0 + sat.Dy * dragP, 8f, Size - 8f);

            float landBloom = st > 0.65f ? 1f + 0.30f * EbruNoise.Smoothstep(0.65f, 1.0f, st) : 0.72f + 0.28f * st;
            float curR = sat.R * landBloom;

            float airStretch = (1f - st) * 0.55f;
            int padS = (int)MathF.Ceiling(curR * (1f + airStretch)) + 2;
            int sx0 = Math.Max(0, (int)MathF.Floor(curX - padS));
            int sy0 = Math.Max(0, (int)MathF.Floor(curY - padS));
            int sx1 = Math.Min(Size, (int)MathF.Ceiling(curX + padS));
            int sy1 = Math.Min(Size, (int)MathF.Ceiling(curY + padS));
            ExpandBounds(sx0, sy0, sx1, sy1);

            var pig = sat.UseB ? drop.PB : drop.PA;
            float invStretch = 1f / (1f + airStretch);

            for (int py = sy0; py < sy1; py++)
            {
                float ddy = py - curY;
                int rowOff = py * Size;
                for (int px = sx0; px < sx1; px++)
                {
                    float ddx = px - curX;
                    float along = ddx * sat.Ux + ddy * sat.Uy;
                    float perp = -ddx * sat.Uy + ddy * sat.Ux;
                    float norm = MathF.Sqrt((along * invStretch) * (along * invStretch) + perp * perp) / curR;
                    if (norm > 1.0f) continue;

                    float sa = (1f - EbruNoise.Smoothstep(0.55f, 1.0f, norm)) * (0.72f + 0.22f * st);
                    var col = norm > 0.56f ? pig.Halo : pig.Mid;
                    int oi = (rowOff + px) * 4;
                    float da = dstBuf[oi + 3] / 255f;
                    float invSa = 1f - sa;
                    float outA = sa + da * invSa;
                    float invOutA = 1f / outA;
                    dstBuf[oi]     = (byte)(int)((col.R * sa + dstBuf[oi]     * da * invSa) * invOutA);
                    dstBuf[oi + 1] = (byte)(int)((col.G * sa + dstBuf[oi + 1] * da * invSa) * invOutA);
                    dstBuf[oi + 2] = (byte)(int)((col.B * sa + dstBuf[oi + 2] * da * invSa) * invOutA);
                    dstBuf[oi + 3] = (byte)Math.Min(255, (int)(outA * 255f));
                }
            }
        }
    }

    private void RenderWithMicroDrift(long nowMs)
    {
        float dtSec = (nowMs - _driftStartMs) * 0.001f;
        int offX = (int)MathF.Round(MathF.Sin(dtSec * 2.4f + _driftPhase) * 1.6f + MathF.Cos(dtSec * 1.3f) * 0.7f);
        int offY = (int)MathF.Round(MathF.Cos(dtSec * 2.1f + _driftPhase * 1.3f) * 1.5f);

        if (offX == 0 && offY == 0)
        {
            Array.Copy(_settledBuf, _displayBuf, BufferLen);
            return;
        }

        Array.Clear(_displayBuf, 0, BufferLen);
        int dstXStart = Math.Max(0, offX);
        int dstXEnd = Math.Min(Size, Size + offX);
        int copyBytes = (dstXEnd - dstXStart) * 4;
        if (copyBytes <= 0) return;

        for (int dy = Math.Max(0, offY); dy < Math.Min(Size, Size + offY); dy++)
        {
            int sy = dy - offY;
            int sx = dstXStart - offX;
            Buffer.BlockCopy(_settledBuf, (sy * Size + sx) * 4, _displayBuf, (dy * Size + dstXStart) * 4, copyBytes);
        }
    }

    private void DrawOrganicRipplesInto(byte[] buf, long nowMs)
    {
        for (int i = _ripples.Count - 1; i >= 0; i--)
        {
            var rp = _ripples[i];
            float p = (float)(nowMs - rp.BirthMs) / rp.DurationMs;
            if (p >= 1f)
            {
                _ripples.RemoveAt(i);
                continue;
            }
            float easeP = EbruNoise.EaseOutCubic(p);
            float r = EbruNoise.Lerp(rp.StartR, rp.EndR, easeP);
            float alpha = MathF.Pow(1f - p, 1.65f) * 0.44f;
            if (alpha < 0.01f) continue;

            float halfWidth = EbruNoise.Lerp(2.2f, 0.7f, easeP) * 0.5f + 0.6f;
            int pad = (int)MathF.Ceiling(r * 1.15f + halfWidth + 2f);
            int x0 = Math.Max(0, (int)MathF.Floor(rp.Cx - pad));
            int y0 = Math.Max(0, (int)MathF.Floor(rp.Cy - pad));
            int x1 = Math.Min(Size, (int)MathF.Ceiling(rp.Cx + pad));
            int y1 = Math.Min(Size, (int)MathF.Ceiling(rp.Cy + pad));

            for (int py = y0; py < y1; py++)
            {
                float dy = py - rp.Cy;
                int rowOff = py * Size;
                for (int px = x0; px < x1; px++)
                {
                    float dx = px - rp.Cx;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    if (MathF.Abs(dist - r) > r * 0.16f + halfWidth) continue;

                    float ang = MathF.Atan2(dy, dx);
                    float wobble = 1f + 0.08f * MathF.Sin(2f * ang + rp.Phase) + 0.05f * MathF.Cos(3f * ang - rp.Phase * 1.4f);
                    float effDist = MathF.Abs(dist - r * wobble);
                    if (effDist >= halfWidth) continue;

                    float sa = alpha * (1f - EbruNoise.Smoothstep(0f, halfWidth, effDist));
                    if (sa < 0.008f) continue;

                    int oi = (rowOff + px) * 4;
                    float da = buf[oi + 3] / 255f;
                    float invSa = 1f - sa;
                    float outA = sa + da * invSa;
                    float invOutA = 1f / outA;
                    buf[oi]     = (byte)(int)((rp.RCol * sa + buf[oi]     * da * invSa) * invOutA);
                    buf[oi + 1] = (byte)(int)((rp.GCol * sa + buf[oi + 1] * da * invSa) * invOutA);
                    buf[oi + 2] = (byte)(int)((rp.BCol * sa + buf[oi + 2] * da * invSa) * invOutA);
                    buf[oi + 3] = (byte)Math.Min(255, (int)(outA * 255f));
                }
            }
        }
    }
}
