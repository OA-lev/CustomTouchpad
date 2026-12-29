#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad
{
    public struct PointF2D
    {
        public float X { get; set; }
        public float Y { get; set; }
        public int ID { get; set; }
        public PointF2D(float x, float y, int id = 0) { X = x; Y = y; ID = id; }
    }

    public class GestureTemplate
    {
        public string Name { get; set; }
        public List<PointF2D> Points { get; set; }
        public bool OrientationSensitive { get; }
        public GestureTemplate(string name, List<PointF2D>? points, bool isAlreadyNormalized = false, bool orientationSensitive = false)
        {
            Name = name ?? string.Empty;
            OrientationSensitive = orientationSensitive;
            // Never retain aliases to caller/settings points. Malformed saved data is ignored.
            Points = isAlreadyNormalized
                ? (Dollar1.IsValidTemplate(points) ? new List<PointF2D>(points!) : new List<PointF2D>())
                : Dollar1.Normalize(points, orientationSensitive);
        }
    }

    public sealed record GestureRecognitionResult(string Name, float Score, float SecondScore, bool Accepted, string Reason);

    // $1-compatible single paths, extended with explicit, ordered pen-up boundaries.
    public static class Dollar1
    {
        public const int NumPoints = 64;
        public const string NoMatch = "EŞLEŞME BULUNAMADI";
        public const double OrientationToleranceRadians = Math.PI / 9;
        private const double SquareSize = 250.0;
        private const double HalfDiagonal = SquareSize * 0.7071067811865475244;
        private const double AngleRange = Math.PI / 4.0;
        private const double AnglePrecision = Math.PI / 90.0;
        private const double Phi = 0.6180339887498948482;
        private const double MinimumPathLength = 0.000001;
        private const double ThinAxisRatio = 0.000001;
        private const int MaximumInputPoints = 65536;

        private readonly struct Sample
        {
            public readonly double X, Y;
            public readonly int ID;
            public Sample(double x, double y, int id) { X = x; Y = y; ID = id; }
        }

        public static List<PointF2D> Normalize(List<PointF2D>? points)
        {
            TryNormalize(points, false, out var normalized, out _);
            return normalized;
        }

        public static List<PointF2D> Normalize(List<PointF2D>? points, bool orientationSensitive)
        {
            TryNormalize(points, orientationSensitive, out var normalized, out _);
            return normalized;
        }

        public static bool TryNormalize(List<PointF2D>? points, out List<PointF2D> normalized, out string hata)
        {
            return TryNormalize(points, false, out normalized, out hata);
        }

        public static bool TryNormalize(List<PointF2D>? points, bool orientationSensitive, out List<PointF2D> normalized, out string hata)
        {
            normalized = new List<PointF2D>();
            hata = string.Empty;
            if (points == null || points.Count < 2 || points.Count > MaximumInputPoints)
            {
                hata = "Çizim en az iki nokta içermeli ve nokta sınırını aşmamalı.";
                return false;
            }
            var clean = new List<Sample>(points.Count);
            int strokeId = 0;
            int previousSourceId = points[0].ID;
            var seenIds = new HashSet<int> { points[0].ID };
            foreach (var point in points)
            {
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
                {
                    hata = "Çizimde geçersiz koordinat var.";
                    return false;
                }
                if (clean.Count > 0 && point.ID != previousSourceId)
                {
                    if (!seenIds.Add(point.ID) || ++strokeId >= 8) { hata = "Çizgi sırası geçersiz veya sekiz parçadan fazla."; return false; }
                }
                if (clean.Count == 0 || clean[clean.Count - 1].ID != strokeId || clean[clean.Count - 1].X != point.X || clean[clean.Count - 1].Y != point.Y)
                    clean.Add(new Sample(point.X, point.Y, strokeId));
                previousSourceId = point.ID;
            }
            if (clean.Count < 2)
            {
                hata = "Hareketsiz noktalardan şekil oluşturulamaz.";
                return false;
            }
            // Allocate the same sample count per ordered stroke; never sample a lift through the air.
            var samples = new Sample[NumPoints];
            int output = 0;
            for (int id = 0; id <= strokeId; id++)
            {
                var path = clean.Where(point => point.ID == id).ToArray();
                var lengths = new double[path.Length];
                for (int i = 1; i < path.Length; i++) lengths[i] = lengths[i - 1] + Distance(path[i - 1].X, path[i - 1].Y, path[i].X, path[i].Y);
                double total = lengths.Length == 0 ? 0 : lengths[^1];
                if (path.Length < 2 || !double.IsFinite(total) || total <= MinimumPathLength)
                { hata = "Her çizgi parçası en az iki farklı nokta içermeli."; return false; }
                int count = NumPoints / (strokeId + 1) + (id < NumPoints % (strokeId + 1) ? 1 : 0);
                int segment = 1;
                for (int i = 0; i < count; i++)
                {
                    double target = total * i / (count - 1);
                    while (segment < path.Length - 1 && lengths[segment] < target) segment++;
                    double fraction = (target - lengths[segment - 1]) / (lengths[segment] - lengths[segment - 1]);
                    var a = path[segment - 1]; var b = path[segment];
                    samples[output++] = new Sample(a.X + fraction * (b.X - a.X), a.Y + fraction * (b.Y - a.Y), id);
                }
            }
            if (orientationSensitive)
            {
                double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
                double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
                for (int i = 0; i < NumPoints; i++)
                {
                    minX = Math.Min(minX, samples[i].X); maxX = Math.Max(maxX, samples[i].X);
                    minY = Math.Min(minY, samples[i].Y); maxY = Math.Max(maxY, samples[i].Y);
                }
                double width = maxX - minX, height = maxY - minY, largest = Math.Max(width, height);
                if (!double.IsFinite(largest) || largest <= MinimumPathLength)
                {
                    hata = "Çizimin geometrik boyutu geçersiz.";
                    return false;
                }
                // Uniform scaling preserves orientation and aspect ratio without thin-axis flattening.
                double scale = SquareSize / Math.Max(width, height);
                double meanX = 0, meanY = 0;
                foreach (var point in samples) { meanX += point.X * scale; meanY += point.Y * scale; }
                meanX /= NumPoints; meanY /= NumPoints;
                foreach (var point in samples)
                    normalized.Add(new PointF2D((float)(point.X * scale - meanX), (float)(point.Y * scale - meanY), point.ID));
            }
            else
            {
                double cx = 0, cy = 0;
                foreach (var point in samples) { cx += point.X; cy += point.Y; }
                cx /= NumPoints; cy /= NumPoints;
                double angle = Math.Atan2(cy - samples[0].Y, cx - samples[0].X);
                double cos = Math.Cos(-angle), sin = Math.Sin(-angle);
                double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
                double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
                var rotated = new Sample[NumPoints];
                for (int i = 0; i < NumPoints; i++)
                {
                    double x = samples[i].X - cx, y = samples[i].Y - cy;
                    rotated[i] = new Sample(x * cos - y * sin, x * sin + y * cos, samples[i].ID);
                    minX = Math.Min(minX, rotated[i].X); maxX = Math.Max(maxX, rotated[i].X);
                    minY = Math.Min(minY, rotated[i].Y); maxY = Math.Max(maxY, rotated[i].Y);
                }
                double width = maxX - minX, height = maxY - minY, largest = Math.Max(maxX - minX, maxY - minY);
                if (!double.IsFinite(largest) || largest <= MinimumPathLength)
                {
                    hata = "Çizimin geometrik boyutu geçersiz.";
                    return false;
                }
                // Suppress round-off noise on a straight stroke instead of stretching it into a shape.
                double scaleX = width <= largest * ThinAxisRatio ? 0 : SquareSize / width;
                double scaleY = height <= largest * ThinAxisRatio ? 0 : SquareSize / height;
                double meanX = 0, meanY = 0;
                foreach (var point in rotated) { meanX += point.X * scaleX; meanY += point.Y * scaleY; }
                meanX /= NumPoints; meanY /= NumPoints;
                foreach (var point in rotated)
                    normalized.Add(new PointF2D((float)(point.X * scaleX - meanX), (float)(point.Y * scaleY - meanY), point.ID));
            }
            if (!IsValidTemplate(normalized))
            {
                normalized.Clear(); hata = "Çizim geçerli bir şablona dönüştürülemedi.";
                return false;
            }
            return true;
        }

        public static bool IsValidTemplate(IReadOnlyList<PointF2D>? points)
        {
            if (points == null || points.Count != NumPoints) return false;
            double length = 0;
            for (int i = 0; i < points.Count; i++)
            {
                if (!float.IsFinite(points[i].X) || !float.IsFinite(points[i].Y)) return false;
                if (i > 0) length += Distance(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y);
            }
            return double.IsFinite(length) && length > MinimumPathLength;
        }

        public static string Recognize(List<PointF2D>? rawPoints, List<GestureTemplate>? templates, float scoreThreshold, out float score)
        {
            var result = RecognizeDetailed(rawPoints, templates, scoreThreshold);
            score = result.Score;
            return result.Accepted ? result.Name : NoMatch;
        }

        public static GestureRecognitionResult RecognizeDetailed(List<PointF2D>? rawPoints, List<GestureTemplate>? templates, float scoreThreshold, float minimumMargin = 0.06f)
        {
            if (rawPoints == null || rawPoints.Count < 3 || templates == null ||
                !float.IsFinite(minimumMargin) || minimumMargin < 0 || minimumMargin > 1 ||
                !float.IsFinite(scoreThreshold) || scoreThreshold < 0 || scoreThreshold > 1)
                return new(NoMatch, 0, 0, false, "Geçersiz çizim veya tanıma ayarı.");

            List<PointF2D>? standardNormalized = null;
            bool standardAttempted = false;
            bool standardSuccess = false;

            List<PointF2D>? orientedNormalized = null;
            bool orientedAttempted = false;
            bool orientedSuccess = false;

            var scores = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var template in templates)
            {
                if (template == null || string.IsNullOrWhiteSpace(template.Name) || !IsValidTemplate(template.Points)) continue;

                List<PointF2D>? normalized;
                double angleRange;
                if (template.OrientationSensitive)
                {
                    if (!orientedAttempted)
                    {
                        orientedAttempted = true;
                        orientedSuccess = TryNormalize(rawPoints, true, out orientedNormalized, out _);
                    }
                    if (!orientedSuccess) continue;
                    normalized = orientedNormalized;
                    angleRange = OrientationToleranceRadians;
                }
                else
                {
                    if (!standardAttempted)
                    {
                        standardAttempted = true;
                        standardSuccess = TryNormalize(rawPoints, false, out standardNormalized, out _);
                    }
                    if (!standardSuccess) continue;
                    normalized = standardNormalized;
                    angleRange = AngleRange;
                }

                double distance = DistanceAtBestAngle(normalized!, template.Points, angleRange);
                if (!double.IsFinite(distance)) continue;
                float value = (float)Math.Clamp(1 - distance / HalfDiagonal, 0, 1);
                if (!scores.TryGetValue(template.Name, out float previous) || value > previous) scores[template.Name] = value;
            }

            // No usable template forced a normalization: validate the drawing as before.
            if (!standardAttempted && !orientedAttempted)
                standardSuccess = TryNormalize(rawPoints, false, out _, out _);

            if (!standardSuccess && !orientedSuccess)
                return new(NoMatch, 0, 0, false, "Geçersiz çizim veya tanıma ayarı.");

            var ranked = scores.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
            if (ranked.Length == 0) return new(NoMatch, 0, 0, false, "Uygun çizgi sayısında şablon yok.");
            float score = ranked[0].Value, second = ranked.Length > 1 ? ranked[1].Value : 0;
            bool accepted = score >= scoreThreshold && (ranked.Length < 2 || score - second >= minimumMargin);
            string reason = score < scoreThreshold ? "Şekil yeterince benzemiyor."
                : !accepted ? "Şekil belirsiz: iki farklı jest birbirine çok yakın; komut gönderilmedi." : "Şekil eşleşti.";
            return new(ranked[0].Key, score, second, accepted, reason);
        }

        // The input must already be normalized. This is a similarity score, not a probability.
        public static float CompareNormalized(IReadOnlyList<PointF2D>? first, IReadOnlyList<PointF2D>? second, bool orientationSensitive = false)
        {
            if (!IsValidTemplate(first) || !IsValidTemplate(second)) return 0;
            double angleRange = orientationSensitive ? OrientationToleranceRadians : AngleRange;
            double distance = DistanceAtBestAngle(first!, second!, angleRange);
            return double.IsFinite(distance) ? (float)Math.Clamp(1 - distance / HalfDiagonal, 0, 1) : 0;
        }

        private static double DistanceAtBestAngle(IReadOnlyList<PointF2D> points, IReadOnlyList<PointF2D> template, double angleRange = AngleRange)
        {
            // Canonical stroke IDs and sample allocation encode the lift boundaries.
            for (int i = 0; i < points.Count; i++) if (points[i].ID != template[i].ID) return double.PositiveInfinity;
            double a = -angleRange, b = angleRange;
            double x1 = Phi * a + (1 - Phi) * b, x2 = (1 - Phi) * a + Phi * b;
            double f1 = DistanceAtAngle(points, template, x1), f2 = DistanceAtAngle(points, template, x2);
            while (Math.Abs(b - a) > AnglePrecision)
            {
                if (f1 < f2)
                {
                    b = x2; x2 = x1; f2 = f1; x1 = Phi * a + (1 - Phi) * b;
                    f1 = DistanceAtAngle(points, template, x1);
                }
                else
                {
                    a = x1; x1 = x2; f1 = f2; x2 = (1 - Phi) * a + Phi * b;
                    f2 = DistanceAtAngle(points, template, x2);
                }
            }
            return Math.Min(f1, f2);
        }

        private static double DistanceAtAngle(IReadOnlyList<PointF2D> points, IReadOnlyList<PointF2D> template, double angle)
        {
            double cx = 0, cy = 0;
            foreach (var point in points) { cx += point.X; cy += point.Y; }
            cx /= points.Count; cy /= points.Count;
            double cos = Math.Cos(angle), sin = Math.Sin(angle), distance = 0;
            for (int i = 0; i < points.Count; i++)
            {
                double x = points[i].X - cx, y = points[i].Y - cy;
                distance += Distance(x * cos - y * sin + cx, x * sin + y * cos + cy, template[i].X, template[i].Y);
            }
            return distance / points.Count;
        }

        private static double Distance(double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public static int GetTouchpadRegion(PointF2D point, float touchpadWidth, float touchpadHeight)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(touchpadWidth) ||
                !float.IsFinite(touchpadHeight) || touchpadWidth <= 0 || touchpadHeight <= 0) return 0;
            int column = Math.Min(2, (int)(Math.Clamp(point.X / touchpadWidth, 0, 1) * 3));
            int row = Math.Min(1, (int)(Math.Clamp(point.Y / touchpadHeight, 0, 1) * 2));
            return row * 3 + column + 1;
        }
    }

    public static class GestureLibrary
    {
        public static List<GestureTemplate> GetTemplates() => new List<GestureTemplate>();
    }
}
