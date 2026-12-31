#nullable enable
using System;
using System.Collections.Generic;

namespace CustomTouchpad
{
    internal static class TouchpadExtras
    {
        public const float CornerWidthPercent = 8f;
        public const float CornerHeightPercent = 10f;

        public static int CornerOf(PointF2D p)
        {
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) return 0;
            float w = TouchContactEngine.Width;
            float h = TouchContactEngine.Height;
            float cornerW = w * (CornerWidthPercent / 100f);
            float cornerH = h * (CornerHeightPercent / 100f);

            if (p.X <= cornerW && p.Y <= cornerH) return 1;
            if (p.X >= w - cornerW && p.Y <= cornerH) return 2;
            if (p.X <= cornerW && p.Y >= h - cornerH) return 3;
            if (p.X >= w - cornerW && p.Y >= h - cornerH) return 4;
            return 0;
        }

        public static bool IsInwardDiagonal(int corner, float dx, float dy)
        {
            bool dirOk = corner switch
            {
                1 => dx > 0f && dy > 0f,
                2 => dx < 0f && dy > 0f,
                3 => dx > 0f && dy < 0f,
                4 => dx < 0f && dy < 0f,
                _ => false
            };
            if (!dirOk || !float.IsFinite(dx) || !float.IsFinite(dy)) return false;

            float ax = Math.Abs(dx) / TouchContactEngine.Width;
            float ay = Math.Abs(dy) / TouchContactEngine.Height;
            float max = Math.Max(ax, ay);
            float min = Math.Min(ax, ay);
            return max > 0f && (min / max) >= 0.45f;
        }

        public static bool TryCornerPull(PointF2D start, PointF2D end, long durationMs, out int corner)
        {
            corner = CornerOf(start);
            if (corner == 0) return false;
            if (durationMs < 30 || durationMs > 750) return false;
            if (!float.IsFinite(start.X) || !float.IsFinite(start.Y) || !float.IsFinite(end.X) || !float.IsFinite(end.Y))
                return false;

            float dx = end.X - start.X;
            float dy = end.Y - start.Y;
            if (!IsInwardDiagonal(corner, dx, dy)) return false;

            return Math.Abs(dx) / TouchContactEngine.Width >= 0.07f
                && Math.Abs(dy) / TouchContactEngine.Height >= 0.07f;
        }

        public static bool TryFlick(IReadOnlyList<PointF2D> points, long durationMs, out SwipeDirection direction)
        {
            direction = default;
            if (points == null || points.Count < 2) return false;
            if (durationMs < 25 || durationMs > 300) return false;

            PointF2D first = points[0];
            PointF2D last = points[points.Count - 1];
            if (!float.IsFinite(first.X) || !float.IsFinite(first.Y) || !float.IsFinite(last.X) || !float.IsFinite(last.Y))
                return false;

            float dx = last.X - first.X;
            float dy = last.Y - first.Y;

            float ax = Math.Abs(dx) / TouchContactEngine.Width * 100f;
            float ay = Math.Abs(dy) / TouchContactEngine.Height * 100f;

            float ana = Math.Max(ax, ay);
            float yan = Math.Min(ax, ay);

            bool isX = ax >= ay;
            if (isX)
            {
                if (ana < 6.5f || ana > 25f) return false;
            }
            else
            {
                if (ana < 10f || ana > 30f) return false;
            }

            if (ana < 2f * yan) return false;

            if (isX)
            {
                if (dx > 0) { direction = SwipeDirection.Right; return true; }
                if (dx < 0) { direction = SwipeDirection.Left; return true; }
                return false;
            }
            else
            {
                if (dy > 0) { direction = SwipeDirection.Down; return true; }
                if (dy < 0) { direction = SwipeDirection.Up; return true; }
                return false;
            }
        }

        public static bool CanStillBeFlick(IReadOnlyList<PointF2D> pendingPoints, PointF2D latest, long elapsedMs)
        {
            if (elapsedMs > 300 || pendingPoints == null || pendingPoints.Count == 0) return false;
            PointF2D first = pendingPoints[0];
            if (!float.IsFinite(first.X) || !float.IsFinite(first.Y) || !float.IsFinite(latest.X) || !float.IsFinite(latest.Y))
                return false;

            float dx = latest.X - first.X;
            float dy = latest.Y - first.Y;
            float ax = Math.Abs(dx) / TouchContactEngine.Width * 100f;
            float ay = Math.Abs(dy) / TouchContactEngine.Height * 100f;
            if (ax > 26f || ay > 31f) return false;

            float ana = Math.Max(ax, ay);
            float yan = Math.Min(ax, ay);
            if (ana >= 6f && ana < 1.8f * yan) return false;
            return true;
        }
    }
}
