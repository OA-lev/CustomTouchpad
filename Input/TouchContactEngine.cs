#nullable enable
using System;
using System.Collections.Generic;

namespace CustomTouchpad
{
    public enum TouchContactKind { Pending, Tap, Drawing, LeftEdge, BottomEdge, Hold, RightEdge, TopEdge, CornerPull }
    public enum TouchContactPhase { Started, Moved, Completed, Cancelled }

    public sealed class TouchContactEvent
    {
        public TouchContactPhase Phase { get; }
        public TouchContactKind Kind { get; }
        public PointF2D Point { get; }
        public float DeltaX { get; }
        public float DeltaY { get; }
        public IReadOnlyList<PointF2D> Points { get; }
        public string Reason { get; }
        public long DurationMilliseconds { get; }

        internal TouchContactEvent(TouchContactPhase phase, TouchContactKind kind,
            PointF2D point, float dx, float dy, IReadOnlyList<PointF2D> points, string reason, long duration)
        {
            Phase = phase; Kind = kind; Point = point; DeltaX = dx; DeltaY = dy;
            Points = points; Reason = reason; DurationMilliseconds = duration;
        }
    }

    /// <summary>
    /// Pure, single-contact interpreter. Time is monotonic milliseconds supplied by the caller.
    /// Only a real lift completes a contact; silence always cancels it.
    /// Coordinates are normalized by the device reader to 1500 x 900 logical units.
    /// </summary>
    public sealed class TouchContactEngine
    {
        public const float Width = 1500f;
        public const float Height = 900f;
        public event Action<TouchContactEvent>? Changed;
        public event Action<PointF2D>? HoldArmed;
        private bool _trainingMode, _enabled = true;
        public bool TrainingMode
        {
            get => _trainingMode;
            set { if (_trainingMode != value) { Cancel("mode-changed"); _trainingMode = value; } }
        }
        public bool Enabled
        {
            get => _enabled;
            set { if (!value) Cancel("disabled"); _enabled = value; }
        }
        public bool HasContact { get; private set; }
        public TouchContactKind CurrentKind { get; private set; }
        public PointF2D LastPoint { get; private set; }
        public int InactivityTimeoutMs { get; set; } = 750;
        public int MaximumContactMs { get; set; } = 15000;
        public int MaximumPoints { get; set; } = 4096;
        public float TapMovementLimit { get; set; } = 35f;
        public float EdgeActivationThreshold { get; set; } = 40f;
        public float DrawingThreshold { get; set; } = 120f;
        public int MaximumTapMs { get; set; } = 450;
        public int HoldMs { get; set; } = 600;
        public int HoldMaxMs { get; set; } = 2500;
        public float HoldMovementLimit { get; set; } = 30f;
        public bool HoldEnabled { get; set; } = true;
        public Func<int, bool>? IsRegionDisabled { get; set; }
        public Func<int, bool>? IsLongHoldAllowed { get; set; }
        public Func<int, bool>? IsCornerPullWanted { get; set; }
        public bool HybridEdgeMode { get; set; }
        public HybridFrameLayout? HybridLayout { get; set; }
        private HybridFrameLayout? _layoutAtStart;

        public static bool IsInEdgeBand(PointF2D point)
            => point.X < Width * 0.085f
            || point.X > Width * 0.915f
            || point.Y > Height * 0.88f
            || (point.Y < Height * 0.11f && point.X >= Width * 0.10f && point.X <= Width * 0.90f);

        private readonly List<PointF2D> _points = new List<PointF2D>();
        private PointF2D _start;
        private long _startedMs, _lastMs;
        private float _maxDistance;
        private bool _awaitLift, _trainingAtStart, _holdArmed, _startedInEdgeBand, _startedInDisabledRegion;

        public void Process(PointF2D point, bool isTouching, long timestampMs)
        {
            if (!isTouching)
            {
                _awaitLift = false;
                if (!HasContact) return;
                if (timestampMs < _lastMs) { Cancel("clock-regressed"); _awaitLift = false; return; }
                if ((timestampMs - _lastMs >= EffectiveInactivityTimeoutMs() && !IsActiveLongHold()) || timestampMs - _startedMs > MaximumContactMs)
                { Cancel("stale-lift"); _awaitLift = false; return; }
                Complete(timestampMs);
                return;
            }

            if (!Enabled) { Cancel("disabled"); _awaitLift = true; return; }
            if (_awaitLift) return;
            if (!Finite(point) || point.X < 0 || point.Y < 0 || point.X > Width || point.Y > Height)
            { Cancel("invalid-coordinate"); _awaitLift = true; return; }

            if (!HasContact)
            {
                var startLayout = HybridEdgeMode ? HybridLayout : null;
                bool inEdge = !TrainingMode && (HybridEdgeMode
                    ? (startLayout != null
                        ? HybridFrameEngine.ClassifyPoint(point, startLayout)
                        : HybridFrameEngine.ClassifyPoint(point)) != HybridZoneId.Center
                    : IsInEdgeBand(point));
                int startRegion = Dollar1.GetTouchpadRegion(point, Width, Height);
                bool inDisabled = !TrainingMode && IsRegionDisabled != null && startRegion > 0 && IsRegionDisabled(startRegion);
                if (inDisabled && !inEdge)
                {
                    _awaitLift = true;
                    return;
                }
                HasContact = true; _trainingAtStart = TrainingMode;
                _layoutAtStart = startLayout;
                _startedInEdgeBand = inEdge;
                _startedInDisabledRegion = inDisabled;
                _startedMs = _lastMs = timestampMs; _start = LastPoint = point; _maxDistance = 0;
                _points.Clear(); _points.Add(point); CurrentKind = TouchContactKind.Pending;
                _holdArmed = false;
                Emit(TouchContactPhase.Started, point, 0, 0, "down", 0, false);
                return;
            }

            if (timestampMs < _lastMs || (timestampMs - _lastMs >= EffectiveInactivityTimeoutMs() && !IsActiveLongHold()))
            { Cancel("report-gap"); return; }
            if (timestampMs - _startedMs > MaximumContactMs) { Cancel("contact-too-long"); return; }
            if (TrainingMode != _trainingAtStart) { Cancel("mode-changed"); return; }

            float dx = point.X - LastPoint.X, dy = point.Y - LastPoint.Y;
            float sampleDistance = (float)Math.Sqrt(dx * dx + dy * dy);
            // Reject a discontinuity rather than turning the old fragment into a successful tap.
            if (sampleDistance > 450f) { Cancel("coordinate-discontinuity"); return; }
            _lastMs = timestampMs;
            float sx = point.X - _start.X, sy = point.Y - _start.Y;
            _maxDistance = Math.Max(_maxDistance, (float)Math.Sqrt(sx * sx + sy * sy));
            CheckHold(timestampMs);
            if (sampleDistance < 2f) return;
            if (_points.Count >= MaximumPoints) { Cancel("point-limit"); return; }
            _points.Add(point); LastPoint = point;

            if (CurrentKind == TouchContactKind.Pending && !_trainingAtStart && _maxDistance >= EdgeActivationThreshold)
            {
                if (HybridEdgeMode)
                {
                    var hz = _layoutAtStart != null
                        ? HybridFrameEngine.ClassifyPoint(_start, _layoutAtStart)
                        : HybridFrameEngine.ClassifyPoint(_start);
                    int hCorner = hz switch
                    {
                        HybridZoneId.K1 => 1,
                        HybridZoneId.K2 => 2,
                        HybridZoneId.K3 => 3,
                        HybridZoneId.K4 => 4,
                        _ => 0
                    };
                    if (hCorner > 0 && IsCornerPullWanted != null && IsCornerPullWanted(hCorner) && TouchpadExtras.IsInwardDiagonal(hCorner, sx, sy))
                        CurrentKind = TouchContactKind.CornerPull;
                    else if (HybridFrameEngine.IsInThinLeftRail(_start) && Math.Abs(sy) >= Math.Abs(sx) * 0.95f)
                        CurrentKind = TouchContactKind.LeftEdge;
                    else if (HybridFrameEngine.IsInThinRightRail(_start) && Math.Abs(sy) >= Math.Abs(sx) * 0.95f)
                        CurrentKind = TouchContactKind.RightEdge;
                    else if (HybridFrameEngine.IsInThinBottomRail(_start) && Math.Abs(sx) >= Math.Abs(sy) * 0.95f)
                        CurrentKind = TouchContactKind.BottomEdge;
                    else if (HybridFrameEngine.IsInThinTopRail(_start) && Math.Abs(sx) >= Math.Abs(sy) * 0.95f)
                        CurrentKind = TouchContactKind.TopEdge;
                }
                else
                {
                    int startCorner = TouchpadExtras.CornerOf(_start);
                    if (startCorner > 0 && IsCornerPullWanted != null && IsCornerPullWanted(startCorner) && TouchpadExtras.IsInwardDiagonal(startCorner, sx, sy))
                        CurrentKind = TouchContactKind.CornerPull;
                    else if (_start.X < Width * 0.085f && Math.Abs(sy) >= Math.Abs(sx) * 0.95f)
                        CurrentKind = TouchContactKind.LeftEdge;
                    else if (_start.X > Width * 0.915f && Math.Abs(sy) >= Math.Abs(sx) * 0.95f)
                        CurrentKind = TouchContactKind.RightEdge;
                    else if (_start.Y > Height * 0.88f && Math.Abs(sx) >= Math.Abs(sy) * 0.95f)
                        CurrentKind = TouchContactKind.BottomEdge;
                    else if (_start.Y < Height * 0.11f && _start.X >= Width * 0.10f && _start.X <= Width * 0.90f && Math.Abs(sx) >= Math.Abs(sy) * 0.95f)
                        CurrentKind = TouchContactKind.TopEdge;
                }

                // The first edge update includes the movement spent crossing its activation threshold.
                if (CurrentKind is TouchContactKind.LeftEdge or TouchContactKind.RightEdge or TouchContactKind.BottomEdge or TouchContactKind.TopEdge)
                { dx = sx; dy = sy; }
            }

            float effectiveDrawThreshold = _startedInEdgeBand && !_trainingAtStart
                ? Math.Max(DrawingThreshold, 220f)
                : DrawingThreshold;
            if (CurrentKind == TouchContactKind.Pending && !_startedInDisabledRegion && _maxDistance >= effectiveDrawThreshold)
                CurrentKind = TouchContactKind.Drawing;

            Emit(TouchContactPhase.Moved, point, dx, dy, "move", timestampMs - _startedMs, false);
        }

        public void Tick(long timestampMs)
        {
            if (!HasContact) return;
            if (timestampMs < _lastMs || (timestampMs - _lastMs >= EffectiveInactivityTimeoutMs() && !IsActiveLongHold()))
                Cancel("inactivity-timeout");
            else if (timestampMs - _startedMs > MaximumContactMs)
                Cancel("contact-too-long");
            else
                CheckHold(timestampMs);
        }

        public void Cancel(string reason = "cancelled")
        {
            if (!HasContact) return;
            var kind = CurrentKind;
            var point = LastPoint;
            var duration = Math.Max(0, _lastMs - _startedMs);
            HasContact = false; _awaitLift = true; _points.Clear(); CurrentKind = TouchContactKind.Pending;
            _holdArmed = false; _startedInEdgeBand = false; _startedInDisabledRegion = false;
            Changed?.Invoke(new TouchContactEvent(TouchContactPhase.Cancelled, kind, point, 0, 0,
                Array.Empty<PointF2D>(), reason, duration));
        }

        /// <summary>Forget all input on a known mode/device reset; no output command is emitted.</summary>
        public void Reset()
        {
            Cancel("reset");
            _awaitLift = false;
        }

        private void Complete(long timestampMs)
        {
            var kind = CurrentKind;
            long duration = timestampMs - _startedMs;
            if (kind == TouchContactKind.Pending)
            {
                if (_startedInDisabledRegion)
                {
                    Cancel("disabled-region");
                    _awaitLift = false;
                    return;
                }
                if (HoldEnabled && !_trainingAtStart && _maxDistance <= HoldMovementLimit && duration >= HoldMs)
                {
                    if (duration <= HoldMaxMs || IsActiveLongHold())
                        kind = TouchContactKind.Hold;
                    else
                    {
                        Cancel("hold-too-long");
                        _awaitLift = false;
                        return;
                    }
                }
                else if (!_trainingAtStart && _maxDistance <= TapMovementLimit && duration <= MaximumTapMs)
                    kind = TouchContactKind.Tap;
                else { Cancel(_trainingAtStart ? "training-stroke-too-small" : "not-a-tap"); _awaitLift = false; return; }
            }
            if (kind == TouchContactKind.Drawing && _points.Count < 3)
            { Cancel("stroke-too-short"); _awaitLift = false; return; }
            if (kind == TouchContactKind.CornerPull && !TouchpadExtras.TryCornerPull(_start, LastPoint, duration, out _))
            { Cancel("corner-pull-too-short"); _awaitLift = false; return; }
            var completedPoints = Array.AsReadOnly(_points.ToArray());
            var point = LastPoint;
            HasContact = false; _awaitLift = false; _points.Clear(); CurrentKind = TouchContactKind.Pending;
            _holdArmed = false; _startedInEdgeBand = false; _startedInDisabledRegion = false;
            Changed?.Invoke(new TouchContactEvent(TouchContactPhase.Completed, kind, point, 0, 0,
                completedPoints, "lifted", duration));
        }

        private int EffectiveInactivityTimeoutMs()
            => (HoldEnabled && !_trainingAtStart && CurrentKind == TouchContactKind.Pending && !_holdArmed && _maxDistance <= HoldMovementLimit)
                ? Math.Max(InactivityTimeoutMs, HoldMs + 150)
                : InactivityTimeoutMs;

        private bool IsActiveLongHold()
        {
            if (!_holdArmed || IsLongHoldAllowed == null) return false;
            int r = Dollar1.GetTouchpadRegion(_start, Width, Height);
            return r > 0 && IsLongHoldAllowed(r);
        }

        private void CheckHold(long now)
        {
            if (HasContact && HoldEnabled && !_trainingAtStart && CurrentKind == TouchContactKind.Pending
                && !_holdArmed && _maxDistance <= HoldMovementLimit && now - _startedMs >= HoldMs)
            {
                _holdArmed = true;
                HoldArmed?.Invoke(LastPoint);
            }
        }

        private void Emit(TouchContactPhase phase, PointF2D point, float dx, float dy, string reason, long duration, bool snapshot)
        {
            IReadOnlyList<PointF2D> points = snapshot ? Array.AsReadOnly(_points.ToArray()) : Array.Empty<PointF2D>();
            Changed?.Invoke(new TouchContactEvent(phase, CurrentKind, point, dx, dy, points, reason, duration));
        }

        private static bool Finite(PointF2D point) => float.IsFinite(point.X) && float.IsFinite(point.Y);
    }
}
