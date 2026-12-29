using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad;

internal static partial class CoreVerification
{
    private static List<PointF2D> TwoLines() => new() {
        new(400, 200, 0), new(500, 200, 0), new(600, 200, 0), new(700, 200, 0),
        new(400, 500, 1), new(500, 500, 1), new(600, 500, 1), new(700, 500, 1) };

    private static void VerifyGestureChanges()
    {
        Case("gesture_waits_500ms_after_real_lift", () => {
            var gesture = new GestureComposition(); int completed = 0; gesture.Completed += _ => completed++;
            gesture.BeginContact(0); gesture.EndStroke(TrainingV(), 100);
            gesture.Tick(599); Check(completed == 0 && gesture.HasPending, "completed before cooldown");
            gesture.Tick(600); gesture.Tick(700); Check(completed == 1 && !gesture.HasPending, "missing/repeated completion");
        });
        Case("gesture_custom_completion_delay_provider_updates_deadline", () => {
            var gesture = new GestureComposition { CompletionDelayProvider = () => 800 };
            int completed = 0; gesture.Completed += _ => completed++;
            gesture.BeginContact(0); gesture.EndStroke(TrainingV(), 100);
            gesture.Tick(899); Check(completed == 0 && gesture.HasPending, "completed before custom cooldown");
            gesture.Tick(900); Check(completed == 1 && !gesture.HasPending, "did not complete at custom cooldown");
        });
        Case("gesture_two_contacts_one_result_with_lift_boundary", () => {
            var gesture = new GestureComposition(); IReadOnlyList<PointF2D>? result = null;
            gesture.Completed += points => result = points;
            gesture.BeginContact(0); gesture.EndStroke(TrainingV(), 100); gesture.BeginContact(599);
            gesture.Tick(800); Check(result == null, "recognized while second finger contact held");
            gesture.EndStroke(TrainingV(), 900); gesture.Tick(1399); Check(result == null, "did not restart cooldown");
            gesture.Tick(1400); Check(result?.Count == 18 && result.Take(9).All(point => point.ID == 0) && result.Skip(9).All(point => point.ID == 1), "paths fused or lost");
        });
        Case("gesture_gap_at_deadline_starts_separate_result", () => {
            var gesture = new GestureComposition(); int completed = 0; gesture.Completed += _ => completed++;
            gesture.BeginContact(0); gesture.EndStroke(TrainingV(), 100); gesture.BeginContact(600);
            Check(completed == 1 && gesture.StrokeCount == 0, "deadline gesture joined next");
            gesture.EndStroke(TrainingV(), 700); gesture.Tick(1200); Check(completed == 2, "second gesture lost");
        });
        Case("gesture_pending_cancel_never_dispatches", () => {
            var gesture = new GestureComposition(); int completed = 0; gesture.Completed += _ => completed++;
            gesture.BeginContact(0); gesture.EndStroke(TrainingV(), 100); gesture.Cancel("external-mouse"); gesture.Tick(2000);
            Check(completed == 0 && !gesture.HasPending, "cancelled cooldown dispatched");
        });
        Case("gesture_stroke_and_time_bounds_cancel", () => {
            var gesture = new GestureComposition(); int cancelled = 0, completed = 0;
            gesture.Cancelled += _ => cancelled++; gesture.Completed += _ => completed++;
            for (int i = 0; i < 9; i++) { gesture.BeginContact(i * 50); gesture.EndStroke(TrainingV(), i * 50 + 20); }
            Check(cancelled == 1 && !gesture.HasPending && completed == 0, "unbounded strokes");
            gesture.BeginContact(1000); gesture.EndStroke(TrainingV(), 1100); gesture.BeginContact(1200); gesture.Tick(22000);
            Check(cancelled == 2 && !gesture.HasPending && completed == 0, "unbounded composition lifetime");
        });
        Case("multistroke_resampling_keeps_boundaries_and_exact_64", () => {
            var raw = TwoLines(); var original = raw.ToArray(); var normalized = Dollar1.Normalize(raw);
            Check(normalized.Count == 64 && normalized.Take(32).All(point => point.ID == 0) && normalized.Skip(32).All(point => point.ID == 1), "resampled through lift");
            Check(raw.SequenceEqual(original), "caller points mutated");
            // Each straight component remains straight; the transition has no interpolated samples.
            var first = normalized.Take(32).ToArray(); var second = normalized.Skip(32).ToArray();
            float dx = first[^1].X - first[0].X, dy = first[^1].Y - first[0].Y;
            Check(first.All(point => Math.Abs((point.X - first[0].X) * dy - (point.Y - first[0].Y) * dx) < .1f), "artificial path in first stroke");
            Check(second.All(point => Math.Abs((point.X - second[0].X) * dy - (point.Y - second[0].Y) * dx) < .1f), "artificial path in second stroke");
        });
        Case("multistroke_rejects_point_only_and_reused_ids", () => {
            Check(!Dollar1.TryNormalize(new() { new(0, 0, 0), new(100, 0, 0), new(300, 300, 1) }, out _, out _), "point-only stroke stretched through air");
            Check(!Dollar1.TryNormalize(new() { new(0, 0, 0), new(100, 0, 1), new(300, 300, 0) }, out _, out _), "interleaved strokes accepted");
        });
        Case("multistroke_training_persists_ids_and_matches_itself", () => {
            Check(SablonUretici.TryCreateTemplate("TWO_LINES", new() { TwoLines(), TwoLines(), TwoLines() }, out var template, out string error), error);
            Check(template.Points[^1].ID == 1 && Dollar1.Recognize(TwoLines(), new() { template }, .7f, out _) == "TWO_LINES", "training erased lifts");
            var continuous = TwoLines().Select(point => new PointF2D(point.X, point.Y)).ToList();
            Check(Dollar1.Recognize(continuous, new() { template }, .7f, out _) == Dollar1.NoMatch, "one path matched two paths");
        });
        Case("training_wrong_stroke_count_retries_without_advancing", () => {
            var session = new GestureTrainingSession(); session.Submit(TwoLines()); session.ConfirmFirst();
            var wrong = TwoLines().Select(point => new PointF2D(point.X, point.Y)).ToList();
            Check(!session.Submit(wrong).Accepted && session.AcceptedCount == 1, "wrong stroke count accepted");
            Check(session.Submit(TwoLines()).Accepted && session.AcceptedCount == 2, "correct retry blocked");
        });
        Case("recognizer_ambiguous_different_names_rejected", () => {
            var result = Dollar1.RecognizeDetailed(TrainingV(), new() { new("V", TrainingV()), new("OTHER", TrainingV()) }, .7f);
            Check(!result.Accepted && result.Score > .9 && result.SecondScore > .9 && result.Reason.Contains("belirsiz"), "ambiguous gesture executed");
        });
        Case("recognizer_duplicate_examples_of_same_name_do_not_compete", () => {
            var result = Dollar1.RecognizeDetailed(TrainingV(), new() { new("V", TrainingV()), new("V", TrainingV()) }, .7f);
            Check(result.Accepted && result.Name == "V", "same class treated as ambiguity");
        });
        Case("recognizer_rotation_alias_is_rejected_instead_of_inventing_direction", () => {
            var horizontal = new List<PointF2D> { new(0, 0), new(100, 0), new(200, 0) };
            var vertical = new List<PointF2D> { new(0, 0), new(0, 100), new(0, 200) };
            var result = Dollar1.RecognizeDetailed(horizontal, new() { new("HORIZONTAL", horizontal), new("VERTICAL", vertical) }, .7f);
            Check(!result.Accepted && result.Score > .9 && result.SecondScore > .9, "rotation-invariant data falsely distinguished orientation");
        });
    }
}
