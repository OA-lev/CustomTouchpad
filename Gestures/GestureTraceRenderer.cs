using System;
using System.Collections.Generic;
using System.Drawing;

namespace CustomTouchpad;

public static class GestureTraceRenderer
{
    // Pen-up boundaries are never joined, including previews and pending confirmation.
    public static void Draw(Graphics graphics, IReadOnlyList<PointF2D> points, Pen pen, Func<PointF2D, PointF> project)
    {
        var stroke = new List<PointF>();
        for (int index = 0; index <= points.Count; index++)
        {
            if (index == points.Count || index > 0 && points[index].ID != points[index - 1].ID)
            {
                if (stroke.Count > 1) graphics.DrawLines(pen, stroke.ToArray());
                stroke.Clear();
            }
            if (index < points.Count) stroke.Add(project(points[index]));
        }
    }
}
