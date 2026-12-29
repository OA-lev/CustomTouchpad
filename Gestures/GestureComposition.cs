using System;
using System.Collections.Generic;

namespace CustomTouchpad;

/// <summary>Collect separate pen-down paths; lifting releases the cursor immediately, not the gesture.</summary>
public sealed class GestureComposition
{
    private readonly List<PointF2D> _points = new();
    private bool _contact;
    private long _started, _deadline;
    public const int CompletionDelayMs = 500;
    public const int MinCompletionDelayMs = 200;
    public const int MaxCompletionDelayMs = 1500;
    public const int MaximumStrokes = 8;
    public const int MaximumPoints = 8192;
    public Func<int>? CompletionDelayProvider { get; set; }
    public int CurrentCompletionDelayMs => Math.Clamp(CompletionDelayProvider?.Invoke() ?? CompletionDelayMs, MinCompletionDelayMs, MaxCompletionDelayMs);
    public bool HasPending => StrokeCount > 0;
    public int StrokeCount { get; private set; }
    public event Action<IReadOnlyList<PointF2D>>? Completed;
    public event Action<string>? Cancelled;

    public void BeginContact(long now)
    {
        Tick(now);
        if (!HasPending) _started = now;
        _contact = true;
    }

    public bool EndStroke(IReadOnlyList<PointF2D> points, long now)
    {
        if (!_contact) return false;
        if (now < _started || now - _started > 20000 || StrokeCount >= MaximumStrokes ||
            points.Count < 2 || _points.Count + points.Count > MaximumPoints)
        { Cancel("gesture-limit"); return false; }
        foreach (var point in points)
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) { Cancel("invalid-gesture-point"); return false; }
        foreach (var point in points) _points.Add(new PointF2D(point.X, point.Y, StrokeCount));
        _contact = false;
        StrokeCount++;
        _deadline = now + CurrentCompletionDelayMs;
        return true;
    }

    public void Tick(long now)
    {
        if (!HasPending) return;
        if (now < _started || now - _started > 20000) { Cancel("gesture-timeout"); return; }
        if (_contact || now < _deadline) return;
        var completed = Array.AsReadOnly(_points.ToArray());
        Reset();
        Completed?.Invoke(completed);
    }

    public void Cancel(string reason)
    {
        bool existed = HasPending || _contact;
        Reset();
        if (existed) Cancelled?.Invoke(reason);
    }
    private void Reset() { _points.Clear(); StrokeCount = 0; _contact = false; _started = _deadline = 0; }
}
