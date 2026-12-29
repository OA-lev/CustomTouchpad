#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad;

/// <summary>
/// TipTap (1+1) algılayıcısı: bir parmak sabit dururken diğer parmağın soluna/sağına yaptığı hızlı dokunuşu yakalar.
/// </summary>
public sealed class TipTapDetector
{
    public int AnchorMinLeadMs { get; set; } = 50;
    public int TapMaxMs { get; set; } = 260;
    public float AnchorMaxMovePercent { get; set; } = 3.5f;
    public float TapMaxMovePercent { get; set; } = 3.5f;
    public float MinHorizontalGapPercent { get; set; } = 4.5f;
    public int RepeatCooldownMs { get; set; } = 60;

    public event Action<SwipeDirection>? Recognized;

    public bool IsTracking => _anchorId.HasValue && _tapId.HasValue;

    private long _lastObservedMs = -1;
    private long _lastFiredMs = long.MinValue;
    private bool _suppressedUntilAllUp;

    private int? _anchorId;
    private long _anchorDownMs;
    private PointF2D _anchorStart;
    private PointF2D _anchorLast;
    private bool _anchorMoved;

    private int? _tapId;
    private long _tapDownMs;
    private PointF2D _tapStart;
    private PointF2D _tapLast;
    private bool _tapMoved;

    public void Process(TouchpadReport frame, long nowMs)
    {
        if (frame == null || nowMs < 0 || (_lastObservedMs >= 0 && nowMs < _lastObservedMs))
        {
            Cancel("clock");
            return;
        }
        _lastObservedMs = nowMs;

        if (!frame.IsCompleteFrame) return;

        IReadOnlyList<TouchpadContact>? contacts = frame.Contacts == null
            ? null
            : frame.Contacts.Take(Math.Clamp(frame.ContactCount, 0, frame.Contacts.Count)).ToList();

        var touching = new List<TouchpadContact>(3);
        var seenIds = new HashSet<int>();
        if (contacts != null)
        {
            for (int i = 0; i < contacts.Count; i++)
            {
                var c = contacts[i];
                if (c != null && c.IsTouching && seenIds.Add(c.ContactId))
                    touching.Add(c);
            }
        }

        if (_suppressedUntilAllUp)
        {
            if (touching.Count == 0)
                _suppressedUntilAllUp = false;
            return;
        }

        if (touching.Count == 0)
        {
            ResetCandidate();
            return;
        }

        for (int i = 0; i < touching.Count; i++)
        {
            if (!touching[i].IsConfident)
            {
                ResetCandidate();
                _suppressedUntilAllUp = true;
                return;
            }
        }

        if (touching.Count >= 3)
        {
            ResetCandidate();
            _suppressedUntilAllUp = true;
            return;
        }

        if (touching.Count == 1)
        {
            var c = touching[0];
            if (_anchorId == null)
            {
                _anchorId = c.ContactId;
                _anchorDownMs = nowMs;
                _anchorStart = c.Point;
                _anchorLast = c.Point;
                _anchorMoved = false;
                return;
            }

            if (c.ContactId == _anchorId.Value)
            {
                _anchorLast = c.Point;
                if (MovedBeyond(_anchorStart, c.Point, AnchorMaxMovePercent))
                    _anchorMoved = true;

                if (_tapId != null)
                {
                    long tapDuration = nowMs - _tapDownMs;
                    long lead = _tapDownMs - _anchorDownMs;
                    float dx = _tapStart.X - _anchorStart.X;
                    float absDxPct = MathF.Abs(dx) / TouchContactEngine.Width * 100f;
                    bool cooldownOk = _lastFiredMs == long.MinValue || nowMs - _lastFiredMs >= RepeatCooldownMs;

                    bool valid = !_anchorMoved && !_tapMoved
                        && lead >= AnchorMinLeadMs
                        && tapDuration <= TapMaxMs
                        && absDxPct >= MinHorizontalGapPercent
                        && cooldownOk;

                    _tapId = null;
                    _tapMoved = false;

                    if (valid)
                    {
                        _lastFiredMs = nowMs;
                        Recognized?.Invoke(dx < 0 ? SwipeDirection.Left : SwipeDirection.Right);
                    }
                }
                return;
            }

            // Çapa parmağı kalkmış, yalnız 2. parmak kalmış → artık 1+1 değil
            ResetCandidate();
            _suppressedUntilAllUp = true;
            return;
        }

        // touching.Count == 2
        if (_anchorId == null)
        {
            // İki parmak ilk karede aynı anda indi (eşzamanlı 2 parmak jesti)
            ResetCandidate();
            _suppressedUntilAllUp = true;
            return;
        }

        TouchpadContact? anchor = null;
        TouchpadContact? second = null;
        for (int i = 0; i < touching.Count; i++)
        {
            var c = touching[i];
            if (c.ContactId == _anchorId.Value) anchor = c;
            else second = c;
        }

        if (anchor == null || second == null)
        {
            ResetCandidate();
            _suppressedUntilAllUp = true;
            return;
        }

        _anchorLast = anchor.Point;
        if (MovedBeyond(_anchorStart, anchor.Point, AnchorMaxMovePercent))
            _anchorMoved = true;

        if (_tapId == null)
        {
            if (_anchorMoved || nowMs - _anchorDownMs < AnchorMinLeadMs)
            {
                ResetCandidate();
                _suppressedUntilAllUp = true;
                return;
            }

            _tapId = second.ContactId;
            _tapDownMs = nowMs;
            _tapStart = second.Point;
            _tapLast = second.Point;
            _tapMoved = false;
            return;
        }

        if (second.ContactId == _tapId.Value)
        {
            _tapLast = second.Point;
            if (MovedBeyond(_tapStart, second.Point, TapMaxMovePercent))
                _tapMoved = true;
            return;
        }

        ResetCandidate();
        _suppressedUntilAllUp = true;
    }

    public void Cancel(string reason)
    {
        bool hadContact = _anchorId.HasValue || _tapId.HasValue;
        ResetCandidate();
        if (hadContact)
            _suppressedUntilAllUp = true;
    }

    public void Reset()
    {
        ResetCandidate();
        _suppressedUntilAllUp = false;
        _lastObservedMs = -1;
        _lastFiredMs = long.MinValue;
    }

    private void ResetCandidate()
    {
        _anchorId = null;
        _anchorMoved = false;
        _tapId = null;
        _tapMoved = false;
    }

    private static bool MovedBeyond(PointF2D start, PointF2D current, float maxPercent)
    {
        float dxPct = MathF.Abs(current.X - start.X) / TouchContactEngine.Width * 100f;
        float dyPct = MathF.Abs(current.Y - start.Y) / TouchContactEngine.Height * 100f;
        return dxPct > maxPercent || dyPct > maxPercent;
    }
}
