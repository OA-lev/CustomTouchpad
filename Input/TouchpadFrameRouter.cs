#nullable enable
using System;
using System.Collections.Generic;

namespace CustomTouchpad
{
    /// <summary>
    /// Pure, single-owner routing between descriptor-decoded frames and one-contact input.
    /// No native calls, UI, timers or application commands. Time is monotonic milliseconds.
    /// </summary>
    public sealed class TouchpadFrameRouter
    {
        private const int MaximumClickAgeMs = 250;
        private bool _enabled = true;
        private bool _suppressed, _hasActiveTouch, _leftButton, _rightButton, _hasRecentContact;
        private string _suppressionReason = string.Empty;
        private int? _contactId;
        private PointF2D _lastPoint;
        private long _lastContactAt, _lastObservedAt = -1;

        public event Action<PointF2D, bool>? Touch;
        public event Action<string>? Cancelled;
        public event Action<bool, PointF2D>? PhysicalClick;

        public IntPtr SelectedDevice { get; private set; }
        internal bool TrySelectDevice(IntPtr device)
        {
            if (device == IntPtr.Zero) return false;
            if (SelectedDevice == IntPtr.Zero) SelectedDevice = device;
            return SelectedDevice == device;
        }
        public bool IsSuppressed => _suppressed;
        public int? PrimaryContactId => _contactId;
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                if (!value)
                {
                    if (_hasActiveTouch) Suppress("disabled");
                    else { _contactId = null; _hasRecentContact = false; Cancelled?.Invoke("disabled"); }
                }
                else if (!_hasActiveTouch)
                {
                    _suppressed = false;
                    _suppressionReason = string.Empty;
                }
            }
        }

        public void Process(TouchpadReport? frame, long nowMs)
        {
            if (frame == null || frame.Device == IntPtr.Zero) return;
            if (SelectedDevice == IntPtr.Zero) SelectedDevice = frame.Device;
            if (SelectedDevice != frame.Device) return;
            if (nowMs < 0 || nowMs < _lastObservedAt)
            {
                Suppress("clock-regressed");
                return;
            }
            _lastObservedAt = nowMs;

            bool leftRise = false, rightRise = false;
            if (frame.HasButtonData)
            {
                leftRise = frame.LeftButton && !_leftButton;
                rightRise = frame.RightButton && !_rightButton;
                _leftButton = frame.LeftButton;
                _rightButton = frame.RightButton;
            }

            var active = new List<TouchpadContact>();
            bool malformed = frame.ContactCount < 0 || frame.ContactCount > 32 || frame.Contacts.Count > 32;
            foreach (var contact in frame.Contacts)
            {
                if (contact == null) { malformed = true; continue; }
                if (contact.IsTouching) active.Add(contact);
            }
            bool allUp = frame.IsCompleteFrame && active.Count == 0 && !malformed;
            if (active.Count > 0) _hasActiveTouch = true;
            bool unsafeFrame = malformed || frame.ContactCount > 1 || active.Count > 1;
            foreach (var contact in active)
                unsafeFrame |= !contact.IsConfident || !ValidPoint(contact.Point);
            if (frame.IsCompleteFrame)
            {
                unsafeFrame |= active.Count > frame.ContactCount;
            }
            if (unsafeFrame)
            {
                Suppress(malformed ? "invalid-frame" : "multiple-or-palm-contact");
                if (allUp) Lift();
                return;
            }

            if (!_enabled)
            {
                if (active.Count > 0) _suppressed = true;
                // Forward only an actual complete lift: it releases the downstream
                // await-lift gate without creating any input/command while paused.
                if (allUp) Lift();
                return;
            }
            if (_suppressed)
            {
                if (allUp) Lift();
                return;
            }

            TouchpadContact? current = null;
            if (frame.IsCompleteFrame && active.Count == 1)
            {
                current = active[0];
                if (_contactId.HasValue && current.ContactId != _contactId.Value)
                {
                    Suppress("contact-id-changed");
                    return;
                }
                _contactId = current.ContactId;
                _lastPoint = current.Point;
                _lastContactAt = nowMs;
                _hasRecentContact = true;
            }

            if (leftRise && rightRise)
            {
                Suppress("ambiguous-buttons");
                if (allUp) Lift();
                return;
            }

            // Detect a button before delivering lift. A click and lift in the same
            // frame must cancel the pending touch, not first complete a tap.
            bool fresh = _hasRecentContact && nowMs >= _lastContactAt && nowMs - _lastContactAt <= MaximumClickAgeMs;
            if ((leftRise || rightRise) && fresh)
            {
                var clickPoint = _lastPoint;
                Suppress("physical-click");
                PhysicalClick?.Invoke(leftRise, clickPoint);
                if (allUp) Lift();
                return;
            }

            if (allUp) Lift();
            else if (current != null) Touch?.Invoke(current.Point, true);
            // Incomplete/button-only reports never update or lift a contact.
        }

        public void RemoveDevice(IntPtr device)
        {
            if (device == IntPtr.Zero || device != SelectedDevice) return;
            Clear("device-removed");
        }

        public void Reset() => Clear("reset");
        public void Cancel(string reason)
        {
            if (_hasActiveTouch) Suppress(reason);
            else { _contactId = null; _hasRecentContact = false; Cancelled?.Invoke(reason); }
        }

        private void Lift()
        {
            _contactId = null;
            _hasActiveTouch = false;
            _suppressed = false;
            _suppressionReason = string.Empty;
            Touch?.Invoke(_lastPoint, false);
        }

        private void Suppress(string reason)
        {
            bool changed = !_suppressed || _suppressionReason != reason;
            _suppressed = true;
            _suppressionReason = reason;
            _contactId = null;
            _hasRecentContact = false;
            if (changed) Cancelled?.Invoke(reason);
        }

        private void Clear(string reason)
        {
            SelectedDevice = IntPtr.Zero;
            _contactId = null;
            _suppressed = _hasActiveTouch = _leftButton = _rightButton = _hasRecentContact = false;
            _suppressionReason = string.Empty;
            _lastPoint = default;
            _lastContactAt = 0;
            _lastObservedAt = -1;
            Cancelled?.Invoke(reason);
        }

        private static bool ValidPoint(PointF2D point)
            => float.IsFinite(point.X) && float.IsFinite(point.Y) &&
               point.X >= 0 && point.Y >= 0 && point.X <= TouchContactEngine.Width && point.Y <= TouchContactEngine.Height;
    }
}
