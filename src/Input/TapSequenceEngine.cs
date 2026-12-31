#nullable enable
using System;

namespace CustomTouchpad
{
    /// <summary>
    /// Single-owner, monotonic-time tap grouping. No timers, UI, audio or macro calls.
    /// Call from the same serialized input queue; an animation is not a lock.
    /// </summary>
    public sealed class TapSequenceEngine
    {
        private readonly float _width;
        private readonly float _height;
        private readonly int _timeoutMs;
        private readonly int _maximumTaps;
        private long _lastObservedMs = -1;
        private long _lastTapMs;

        public event Action<int, int>? Completed;
        public event Action<string>? Rejected;

        public Func<int>? TimeoutProvider { get; set; }
        public int CurrentTimeoutMs => Math.Clamp(TimeoutProvider?.Invoke() ?? _timeoutMs, 100, 1500);
        public int Count { get; private set; }
        public int LockedRegion { get; private set; }
        public bool IsRecording => Count > 0;
        public long DeadlineMs => !IsRecording ? -1 :
            (_lastTapMs > long.MaxValue - CurrentTimeoutMs ? long.MaxValue : _lastTapMs + CurrentTimeoutMs);

        public TapSequenceEngine(float width, float height, int timeoutMs = 500, int maxTaps = 3)
        {
            if (!float.IsFinite(width) || width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (!float.IsFinite(height) || height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (timeoutMs < 1) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
            if (maxTaps < 1) throw new ArgumentOutOfRangeException(nameof(maxTaps));
            _width = width; _height = height; _timeoutMs = timeoutMs; _maximumTaps = maxTaps;
        }

        public bool RegisterTap(PointF2D point, long timestampMs)
        {
            if (!ObserveTime(timestampMs)) return false;
            int region = Dollar1.GetTouchpadRegion(point, _width, _height);
            if (region == 0) return Reject("invalid_point");

            // If the UI timer was late, deliver the previous sequence before
            // starting another one. Never silently replace the old taps.
            if (IsRecording && timestampMs > DeadlineMs) Complete();
            if (!IsRecording)
            {
                Count = 1; LockedRegion = region; _lastTapMs = timestampMs;
                return true;
            }
            if (region != LockedRegion) return Reject("different_region");
            if (Count >= _maximumTaps)
            {
                ResetSequence();
                return Reject("too_many_taps");
            }
            Count++;
            _lastTapMs = timestampMs;
            return true;
        }

        public bool Tick(long timestampMs, bool contactPending = false)
        {
            if (!ObserveTime(timestampMs)) return false;
            // A pending physical contact must be resolved by the contact engine
            // first. Silence or a timer tick is never itself a new tap.
            if (contactPending || !IsRecording || timestampMs <= DeadlineMs) return false;
            Complete();
            return true;
        }

        public void Cancel()
        {
            ResetSequence();
            _lastObservedMs = -1;
        }

        private bool ObserveTime(long timestampMs)
        {
            if (timestampMs < 0 || timestampMs < _lastObservedMs) return Reject("invalid_timestamp");
            _lastObservedMs = timestampMs;
            return true;
        }

        private void Complete()
        {
            int region = LockedRegion, count = Count;
            ResetSequence();
            Completed?.Invoke(region, count);
        }

        private void ResetSequence()
        {
            Count = 0; LockedRegion = 0; _lastTapMs = 0;
        }

        private bool Reject(string reason)
        {
            Rejected?.Invoke(reason);
            return false;
        }
    }
}
