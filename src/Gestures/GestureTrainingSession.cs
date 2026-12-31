using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad;

public enum GestureTrainingStage { FirstDrawing, FirstConfirmation, SecondDrawing, ThirdDrawing, Completed }

public sealed record GestureTrainingFeedback(bool Accepted, string Message, float? Similarity = null);

/// <summary>First example is explicitly approved; rejected retries never replace accepted examples.</summary>
public sealed class GestureTrainingSession
{
    private readonly List<List<PointF2D>> _samples = new();
    private readonly List<List<PointF2D>> _normalized = new();
    private List<PointF2D>? _pendingFirst;
    private List<PointF2D>? _pendingNormalized;
    public GestureTrainingStage Stage { get; private set; } = GestureTrainingStage.FirstDrawing;
    public int AcceptedCount => _samples.Count;
    public float SimilarityThreshold { get; }
    public bool OrientationSensitive { get; }
    public IReadOnlyList<PointF2D> FirstDrawing => Array.AsReadOnly((_pendingFirst ?? _samples.FirstOrDefault() ?? new()).ToArray());

    public GestureTrainingSession(float threshold = SablonUretici.MinimumSampleSimilarity, bool orientationSensitive = false)
    {
        if (!float.IsFinite(threshold) || threshold < 0 || threshold > 1) throw new ArgumentOutOfRangeException(nameof(threshold));
        SimilarityThreshold = threshold;
        OrientationSensitive = orientationSensitive;
    }

    public GestureTrainingFeedback Submit(IReadOnlyList<PointF2D> points)
    {
        if (Stage == GestureTrainingStage.FirstConfirmation)
            return new(false, "Confirm or redraw the first shape first.");
        if (Stage == GestureTrainingStage.Completed) return new(false, "All three drawings are already complete.");
        var sample = points?.ToList() ?? new List<PointF2D>();
        if (!Dollar1.TryNormalize(sample, OrientationSensitive, out var normalized, out string error))
            return new(false, "Invalid drawing; please try again. " + error);
        if (Stage == GestureTrainingStage.FirstDrawing)
        {
            _pendingFirst = sample;
            _pendingNormalized = normalized;
            Stage = GestureTrainingStage.FirstConfirmation;
            return new(true, "First drawing captured. Do you want to use this drawing?");
        }

        if (normalized[^1].ID != _normalized[0][^1].ID)
            return new(false, "Stroke count does not match the first shape. Try again; the first drawing is kept.", 0);
        float similarity = _normalized.Min(reference => Dollar1.CompareNormalized(reference, normalized, OrientationSensitive));
        if (similarity < SimilarityThreshold)
            return new(false, $"Drawing {AcceptedCount + 1} is not similar enough (similarity {similarity:F3}; required {SimilarityThreshold:F3}). Try again; the first drawing is kept.", similarity);

        _samples.Add(sample);
        _normalized.Add(normalized);
        Stage = _samples.Count == 3 ? GestureTrainingStage.Completed : GestureTrainingStage.ThirdDrawing;
        return new(true, Stage == GestureTrainingStage.Completed ? "Three matching drawings complete." : $"Drawing 2 accepted (similarity {similarity:F2}). Draw it a 3rd time.", similarity);
    }

    public bool ConfirmFirst()
    {
        if (Stage != GestureTrainingStage.FirstConfirmation || _pendingFirst == null || _pendingNormalized == null) return false;
        _samples.Add(_pendingFirst);
        _normalized.Add(_pendingNormalized);
        _pendingFirst = _pendingNormalized = null;
        Stage = GestureTrainingStage.SecondDrawing;
        return true;
    }

    public bool RetryFirst()
    {
        if (Stage != GestureTrainingStage.FirstConfirmation) return false;
        _pendingFirst = _pendingNormalized = null;
        Stage = GestureTrainingStage.FirstDrawing;
        return true;
    }

    public List<List<PointF2D>> CopyCompletedSamples()
    {
        if (Stage != GestureTrainingStage.Completed) throw new InvalidOperationException("Three confirmed drawings are not complete yet.");
        return _samples.Select(sample => new List<PointF2D>(sample)).ToList();
    }
}
