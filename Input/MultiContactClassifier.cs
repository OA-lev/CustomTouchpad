#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad;

public enum MultiFingerKind { Tap, Swipe, Hold, Pinch, Spread }

public sealed record MultiFingerGesture(MultiFingerKind Kind, int Fingers, SwipeDirection Direction, long CompletedAtMs);

public sealed class MultiContactClassifier
{
    // eşikler (yüzdeler TouchContactEngine.Width/Height'e göre)
    public int TapMaxMs { get; set; } = 250;          // ilk iniş → son kalkış
    public int DownSpreadMs { get; set; } = 100;      // tüm parmakların iniş farkı
    public int LiftSpreadMs { get; set; } = 120;      // ilk kalkış → son kalkış
    public float TapMovePercent { get; set; } = 2f;   // dokunuşta her parmağın en çok yer değiştirmesi (x: %w, y: %h ayrı ayrı)
    public int HoldMinMs { get; set; } = 500;         // basılı tutma en az (ms)
    public bool AllowTwoFingerHold { get; set; }      // yalnız kalıcı Pano Modu etkinken açık
    public int TwoFingerHoldMinMs { get; set; } = 1200; // 2 parmak hareketsiz uzun basma (tüm panoyu sil)
    public float SwipeMinPercent { get; set; } = 12f; // kaydırmada merkez ana eksen hareketi en az (ana eksenin %'si)
    public int SwipeMaxMs { get; set; } = 700;
    public float SwipeAxisRatio { get; set; } = 2f;   // ana/yan hareket oranı (ikisi de yüzde cinsinden)
    public float SpreadChangePercent { get; set; } = 20f; // parmakların merkeze ortalama uzaklığındaki değişim en çok (sıkıştırma/yakınlaştırma reddi)
    public int PinchMaxMs { get; set; } = 800;
    public float PinchMinChangePercent { get; set; } = 25f;
    public float PinchMaxCenterMovePercent { get; set; } = 14f;
    public float PinchMinInitialSpread { get; set; } = 30f;

    public event Action<MultiFingerGesture>? Recognized;
    public event Action<string>? Rejected;   // Türkçe kısa neden; 2 parmak için ASLA çağrılmaz (2 parmak Windows'undur, sessiz)

    public bool IsTracking { get; private set; }          // en az 2 eşzamanlı temas görülmüş aday sürüyor
    public long LastMultiContactAt { get; private set; } = long.MinValue;  // ≥2 güvenilir eşzamanlı temasın görüldüğü son çerçeve zamanı; başlangıç long.MinValue

    private sealed class ContactTrack
    {
        public int ContactId { get; }
        public long DownTimeMs { get; }
        public PointF2D FirstPoint { get; }
        public PointF2D LastPoint { get; set; }
        public float MaxDx { get; set; }
        public float MaxDy { get; set; }
        public long? LiftTimeMs { get; set; }

        public void UpdateLastPoint(PointF2D point)
        {
            LastPoint = point;
            float dx = Math.Abs(point.X - FirstPoint.X);
            float dy = Math.Abs(point.Y - FirstPoint.Y);
            if (dx > MaxDx) MaxDx = dx;
            if (dy > MaxDy) MaxDy = dy;
        }

        public ContactTrack(int contactId, long downTimeMs, PointF2D firstPoint)
        {
            ContactId = contactId;
            DownTimeMs = downTimeMs;
            FirstPoint = firstPoint;
            LastPoint = firstPoint;
            LiftTimeMs = null;
        }
    }

    private readonly Dictionary<int, ContactTrack> _tracks = new();
    private long _lastObservedMs = -1;
    private long _firstDownTimeMs;
    private int _maxFingers;
    private bool _suppressedUntilAllUp;
    private bool _hasLiftedContact;

    public void Process(TouchpadReport frame, long nowMs)
    {
        if (frame == null || nowMs < 0 || (_lastObservedMs >= 0 && nowMs < _lastObservedMs))
        {
            Cancel("clock");
            return;
        }
        _lastObservedMs = nowMs;

        if (!frame.IsCompleteFrame) return;
        // Reports carry fixed slots; entries past ContactCount are padding (id 0, not touching) and
        // must not be read as real contact 0 lifting (seen on the device: every 3-finger tap was rejected).
        IReadOnlyList<TouchpadContact>? contacts = frame.Contacts == null ? null
            : frame.Contacts.Take(Math.Clamp(frame.ContactCount, 0, frame.Contacts.Count)).ToList();

        var touching = new List<TouchpadContact>();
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

        bool hasPalm = false;
        for (int i = 0; i < touching.Count; i++)
        {
            if (!touching[i].IsConfident)
            {
                hasPalm = true;
                break;
            }
        }

        if (hasPalm)
        {
            int seenFingers = Math.Max(_maxFingers, touching.Count);
            ResetCandidate();
            _suppressedUntilAllUp = true;
            if (seenFingers >= 3)
            {
                Rejected?.Invoke("Palm detected; multi-finger gesture ignored.");
            }
            return;
        }

        if (touching.Count == 0)
        {
            if (_tracks.Count == 0) return;

            if (contacts != null)
            {
                foreach (var c in contacts)
                {
                    if (c != null && _tracks.TryGetValue(c.ContactId, out var tr))
                    {
                        tr.UpdateLastPoint(c.Point);
                        if (tr.LiftTimeMs == null)
                            tr.LiftTimeMs = nowMs;
                    }
                }
            }
            foreach (var tr in _tracks.Values)
            {
                if (tr.LiftTimeMs == null)
                    tr.LiftTimeMs = nowMs;
            }

            EvaluateAndReset(nowMs);
            return;
        }

        if (touching.Count >= 2)
        {
            IsTracking = true;
            LastMultiContactAt = nowMs;
            if (touching.Count > _maxFingers)
                _maxFingers = touching.Count;
        }
        else if (_tracks.Count == 0)
        {
            _maxFingers = touching.Count;
        }

        if (_tracks.Count == 0)
        {
            _firstDownTimeMs = nowMs;
            foreach (var c in touching)
            {
                _tracks[c.ContactId] = new ContactTrack(c.ContactId, nowMs, c.Point);
            }
            return;
        }

        var touchingIds = new HashSet<int>(touching.Select(c => c.ContactId));
        if (contacts != null)
        {
            foreach (var c in contacts)
            {
                if (c != null && !c.IsTouching && _tracks.TryGetValue(c.ContactId, out var tr))
                {
                    tr.UpdateLastPoint(c.Point);
                    if (tr.LiftTimeMs == null)
                    {
                        tr.LiftTimeMs = nowMs;
                        _hasLiftedContact = true;
                    }
                }
            }
        }
        foreach (var tr in _tracks.Values)
        {
            if (tr.LiftTimeMs == null && !touchingIds.Contains(tr.ContactId))
            {
                tr.LiftTimeMs = nowMs;
                _hasLiftedContact = true;
            }
        }

        foreach (var c in touching)
        {
            if (_tracks.TryGetValue(c.ContactId, out var existingTrack))
            {
                if (existingTrack.LiftTimeMs != null)
                {
                    int potentialFingers = Math.Max(_maxFingers, touching.Count);
                    ResetCandidate();
                    _suppressedUntilAllUp = true;
                    if (potentialFingers >= 3)
                    {
                        Rejected?.Invoke("New finger touched down during gesture.");
                    }
                    return;
                }
                existingTrack.UpdateLastPoint(c.Point);
            }
            else
            {
                if (_hasLiftedContact || _tracks.Values.Any(t => t.LiftTimeMs != null))
                {
                    int potentialFingers = Math.Max(_maxFingers, touching.Count);
                    ResetCandidate();
                    _suppressedUntilAllUp = true;
                    if (potentialFingers >= 3)
                    {
                        Rejected?.Invoke("New finger touched down during gesture.");
                    }
                    return;
                }

                if (nowMs - _firstDownTimeMs > DownSpreadMs)
                {
                    int potentialFingers = Math.Max(_maxFingers, touching.Count);
                    ResetCandidate();
                    _suppressedUntilAllUp = true;
                    if (potentialFingers >= 3)
                    {
                        Rejected?.Invoke("Fingers did not touch down simultaneously.");
                    }
                    return;
                }

                _tracks[c.ContactId] = new ContactTrack(c.ContactId, nowMs, c.Point);
            }
        }
    }

    public void Cancel(string reason)
    {
        bool hadContact = IsTracking || _tracks.Count > 0;
        ResetCandidate();
        if (hadContact)
            _suppressedUntilAllUp = true;
    }

    public void Reset()
    {
        ResetCandidate();
        LastMultiContactAt = long.MinValue;
        _lastObservedMs = -1;
        _suppressedUntilAllUp = false;
    }

    private void ResetCandidate()
    {
        _tracks.Clear();
        IsTracking = false;
        _maxFingers = 0;
        _firstDownTimeMs = 0;
        _hasLiftedContact = false;
    }

    private void EvaluateAndReset(long nowMs)
    {
        var tracksList = _tracks.Values.ToList();
        int fingers = _maxFingers;

        ResetCandidate();
        _suppressedUntilAllUp = false;

        if (fingers < 2) return;
        if (fingers == 2)
        {
            long minLift2 = tracksList.Min(t => t.LiftTimeMs!.Value);
            long maxLift2 = tracksList.Max(t => t.LiftTimeMs!.Value);
            if (maxLift2 - minLift2 > LiftSpreadMs) return;
            long duration2 = maxLift2 - tracksList.Min(t => t.DownTimeMs);
            if (TryClassifyPinchOrSpread(tracksList, duration2, out var pinch2))
            {
                Recognized?.Invoke(new MultiFingerGesture(pinch2, 2, SwipeDirection.Up, nowMs));
                return;
            }
            if (AllowTwoFingerHold && duration2 >= TwoFingerHoldMinMs)
            {
                float maxMoveX2 = (TapMovePercent / 100f) * TouchContactEngine.Width;
                float maxMoveY2 = (TapMovePercent / 100f) * TouchContactEngine.Height;
                bool stayedStill = tracksList.All(t =>
                    t.MaxDx <= maxMoveX2 &&
                    t.MaxDy <= maxMoveY2 &&
                    Math.Abs(t.LastPoint.X - t.FirstPoint.X) <= maxMoveX2 &&
                    Math.Abs(t.LastPoint.Y - t.FirstPoint.Y) <= maxMoveY2);
                if (stayedStill)
                    Recognized?.Invoke(new MultiFingerGesture(MultiFingerKind.Hold, 2, SwipeDirection.Up, nowMs));
            }
            return;
        }
        if (fingers >= 5)
        {
            Rejected?.Invoke("5 veya daha fazla parmak desteklenmiyor.");
            return;
        }

        long minLift = tracksList.Min(t => t.LiftTimeMs!.Value);
        long maxLift = tracksList.Max(t => t.LiftTimeMs!.Value);
        if (maxLift - minLift > LiftSpreadMs)
        {
            Rejected?.Invoke("Fingers did not lift simultaneously.");
            return;
        }

        long minDown = tracksList.Min(t => t.DownTimeMs);
        long duration = maxLift - minDown;

        float maxMoveX = (TapMovePercent / 100f) * TouchContactEngine.Width;
        float maxMoveY = (TapMovePercent / 100f) * TouchContactEngine.Height;

        bool isTapMovement = tracksList.All(t =>
            Math.Abs(t.LastPoint.X - t.FirstPoint.X) <= maxMoveX &&
            Math.Abs(t.LastPoint.Y - t.FirstPoint.Y) <= maxMoveY);

        if (duration <= TapMaxMs && isTapMovement)
        {
            Recognized?.Invoke(new MultiFingerGesture(MultiFingerKind.Tap, fingers, SwipeDirection.Up, nowMs));
            return;
        }

        if (duration >= HoldMinMs && isTapMovement)
        {
            Recognized?.Invoke(new MultiFingerGesture(MultiFingerKind.Hold, fingers, SwipeDirection.Up, nowMs));
            return;
        }

        bool isSwipe = false;
        SwipeDirection swipeDirection = SwipeDirection.Up;

        if (duration <= SwipeMaxMs)
        {
            float startCenterX = tracksList.Average(t => t.FirstPoint.X);
            float startCenterY = tracksList.Average(t => t.FirstPoint.Y);
            float endCenterX = tracksList.Average(t => t.LastPoint.X);
            float endCenterY = tracksList.Average(t => t.LastPoint.Y);

            float dx = endCenterX - startCenterX;
            float dy = endCenterY - startCenterY;

            float dxp = (dx / TouchContactEngine.Width) * 100f;
            float dyp = (dy / TouchContactEngine.Height) * 100f;

            float absDxp = Math.Abs(dxp);
            float absDyp = Math.Abs(dyp);

            bool isXPrimary = absDxp >= absDyp;
            float ana = isXPrimary ? absDxp : absDyp;
            float yan = isXPrimary ? absDyp : absDxp;

            if (ana >= SwipeMinPercent && ana >= SwipeAxisRatio * yan)
            {
                bool contactsMatch = true;
                if (isXPrimary)
                {
                    float centerDir = Math.Sign(dx);
                    float minRequiredMovement = 0.5f * Math.Abs(dx);
                    foreach (var t in tracksList)
                    {
                        float contactDx = t.LastPoint.X - t.FirstPoint.X;
                        if (Math.Sign(contactDx) != centerDir || Math.Abs(contactDx) < minRequiredMovement)
                        {
                            contactsMatch = false;
                            break;
                        }
                    }
                }
                else
                {
                    float centerDir = Math.Sign(dy);
                    float minRequiredMovement = 0.5f * Math.Abs(dy);
                    foreach (var t in tracksList)
                    {
                        float contactDy = t.LastPoint.Y - t.FirstPoint.Y;
                        if (Math.Sign(contactDy) != centerDir || Math.Abs(contactDy) < minRequiredMovement)
                        {
                            contactsMatch = false;
                            break;
                        }
                    }
                }

                if (contactsMatch)
                {
                    float initialSpread = tracksList.Average(t =>
                        MathF.Sqrt(MathF.Pow(t.FirstPoint.X - startCenterX, 2) + MathF.Pow(t.FirstPoint.Y - startCenterY, 2)));
                    float finalSpread = tracksList.Average(t =>
                        MathF.Sqrt(MathF.Pow(t.LastPoint.X - endCenterX, 2) + MathF.Pow(t.LastPoint.Y - endCenterY, 2)));

                    bool spreadOk = true;
                    if (initialSpread >= 1f)
                    {
                        float spreadChange = Math.Abs(finalSpread - initialSpread) / initialSpread;
                        spreadOk = spreadChange <= (SpreadChangePercent / 100f);
                    }

                    if (spreadOk)
                    {
                        isSwipe = true;
                        if (isXPrimary)
                        {
                            swipeDirection = dx > 0 ? SwipeDirection.Right : SwipeDirection.Left;
                        }
                        else
                        {
                            swipeDirection = dy > 0 ? SwipeDirection.Down : SwipeDirection.Up;
                        }
                    }
                }
            }
        }

        if (isSwipe)
        {
            Recognized?.Invoke(new MultiFingerGesture(MultiFingerKind.Swipe, fingers, swipeDirection, nowMs));
            return;
        }

        if (TryClassifyPinchOrSpread(tracksList, duration, out var pinch34))
        {
            Recognized?.Invoke(new MultiFingerGesture(pinch34, fingers, SwipeDirection.Up, nowMs));
            return;
        }

        Rejected?.Invoke("Multi-finger gesture not recognized (keep still and brief for tap, or move in one direction for swipe).");
    }

    private bool TryClassifyPinchOrSpread(List<ContactTrack> tracksList, long duration, out MultiFingerKind kind)
    {
        kind = default;
        if (duration > PinchMaxMs || tracksList.Count < 2) return false;

        float startCenterX = tracksList.Average(t => t.FirstPoint.X);
        float startCenterY = tracksList.Average(t => t.FirstPoint.Y);
        float endCenterX = tracksList.Average(t => t.LastPoint.X);
        float endCenterY = tracksList.Average(t => t.LastPoint.Y);

        float centerMoveX = (Math.Abs(endCenterX - startCenterX) / TouchContactEngine.Width) * 100f;
        float centerMoveY = (Math.Abs(endCenterY - startCenterY) / TouchContactEngine.Height) * 100f;
        if (Math.Max(centerMoveX, centerMoveY) > PinchMaxCenterMovePercent) return false;

        float initialSpread = tracksList.Average(t =>
            MathF.Sqrt(MathF.Pow(t.FirstPoint.X - startCenterX, 2) + MathF.Pow(t.FirstPoint.Y - startCenterY, 2)));
        if (initialSpread < PinchMinInitialSpread) return false;

        float finalSpread = tracksList.Average(t =>
            MathF.Sqrt(MathF.Pow(t.LastPoint.X - endCenterX, 2) + MathF.Pow(t.LastPoint.Y - endCenterY, 2)));
        float spreadRatio = (finalSpread - initialSpread) / initialSpread;
        if (Math.Abs(spreadRatio) < PinchMinChangePercent / 100f) return false;

        kind = spreadRatio < 0 ? MultiFingerKind.Pinch : MultiFingerKind.Spread;
        return true;
    }
}
