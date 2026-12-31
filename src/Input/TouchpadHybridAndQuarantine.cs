#nullable enable
using System;
using System.Collections.Generic;

namespace CustomTouchpad;

/// <summary>Assembles multi-report ELAN/ThinkPad Precision Touchpad frames by buffering ContactCount == 0 continuations with matching ScanTime.</summary>
internal sealed class HybridFrameAssembler
{
    private readonly List<TouchpadContact> _accumulated = new(16);
    private int _expectedCount;
    private int? _activeScanTime;
    private bool _left;
    private bool _right;
    private bool _hasButtons;

    internal bool IsPending => _expectedCount > 0;

    internal void Reset()
    {
        _accumulated.Clear();
        _expectedCount = 0;
        _activeScanTime = null;
        _left = false;
        _right = false;
        _hasButtons = false;
    }

    internal bool TryAccumulate(
        IntPtr device,
        List<TouchpadContact> reportContacts,
        int contactCount,
        int slotCount,
        int? scanTime,
        bool left,
        bool right,
        bool hasButtons,
        out TouchpadReport frame,
        out string error)
    {
        error = "";
        frame = new TouchpadReport(device, new List<TouchpadContact>(), 0, left, right, hasButtons, false);

        if (contactCount > slotCount)
        {
            // Start a new multi-report frame.
            Reset();
            _expectedCount = contactCount;
            _activeScanTime = scanTime;
            _left = left;
            _right = right;
            _hasButtons = hasButtons;
            AppendContacts(reportContacts);

            if (_accumulated.Count >= _expectedCount)
                return EmitComplete(device, out frame, out error);

            // Awaiting continuation reports (not an error).
            return true;
        }

        if (!IsPending)
        {
            // Orphan continuation: ignore and return an empty non-complete frame.
            Reset();
            return true;
        }

        if (_activeScanTime.HasValue && scanTime.HasValue && _activeScanTime.Value != scanTime.Value)
        {
            // Previous partial frame timed out; reset cleanly.
            Reset();
            return true;
        }

        _left |= left;
        _right |= right;
        _hasButtons |= hasButtons;
        AppendContacts(reportContacts);

        if (_accumulated.Count >= _expectedCount)
            return EmitComplete(device, out frame, out error);

        return true;
    }

    private void AppendContacts(List<TouchpadContact> reportContacts)
    {
        for (int i = 0; i < reportContacts.Count; i++)
        {
            var c = reportContacts[i];
            if (c.IsTouching || _accumulated.Count < _expectedCount)
                _accumulated.Add(c);
        }
    }

    private bool EmitComplete(IntPtr device, out TouchpadReport frame, out string error)
    {
        error = "";
        var finalized = new List<TouchpadContact>(_accumulated.Count);
        for (int i = 0; i < _accumulated.Count; i++) finalized.Add(_accumulated[i]);
        int expected = _expectedCount;
        bool l = _left, r = _right, hb = _hasButtons;
        Reset();

        if (TouchpadHidReader.HasDuplicateActiveId(finalized))
        {
            frame = new TouchpadReport(device, new List<TouchpadContact>(), 0, l, r, hb, false);
            error = "Hibrit çerçevede yinelenen aktif temas kimliği.";
            return false;
        }

        frame = new TouchpadReport(device, finalized, expected, l, r, hb, true);
        return true;
    }
}

/// <summary>Fixed 10-slot contact quarantine (24 ms, ~3 reports @ 125 Hz) that suppresses coordinate jumps during 1->2->3 finger landings.</summary>
internal sealed class TouchpadContactQuarantine
{
    internal const int DefaultQuarantineMs = 24;
    private const int Capacity = 10;

    private struct Slot
    {
        public bool Active;
        public int ContactId;
        public long FirstSeenMs;
        public bool SeenThisFrame;
    }

    private readonly Slot[] _slots = new Slot[Capacity];
    private readonly int _quarantineMs;

    internal TouchpadContactQuarantine(int quarantineMs = DefaultQuarantineMs)
    {
        _quarantineMs = Math.Clamp(quarantineMs, 0, 100);
    }

    internal void BeginFrame()
    {
        for (int i = 0; i < Capacity; i++)
            _slots[i].SeenThisFrame = false;
    }

    internal bool ObserveAndIsQuarantined(int contactId, long nowMs)
    {
        int freeIdx = -1;
        for (int i = 0; i < Capacity; i++)
        {
            if (_slots[i].Active && _slots[i].ContactId == contactId)
            {
                _slots[i].SeenThisFrame = true;
                return (nowMs - _slots[i].FirstSeenMs) < _quarantineMs;
            }
            if (!_slots[i].Active && freeIdx < 0) freeIdx = i;
        }

        if (freeIdx >= 0)
        {
            _slots[freeIdx] = new Slot
            {
                Active = true,
                ContactId = contactId,
                FirstSeenMs = nowMs,
                SeenThisFrame = true
            };
        }
        return _quarantineMs > 0;
    }

    internal void EndFrame()
    {
        for (int i = 0; i < Capacity; i++)
        {
            if (_slots[i].Active && !_slots[i].SeenThisFrame)
                _slots[i].Active = false;
        }
    }

    internal void Reset()
    {
        for (int i = 0; i < Capacity; i++)
            _slots[i] = default;
    }
}
