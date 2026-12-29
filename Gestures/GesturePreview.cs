using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace CustomTouchpad;

public sealed class GesturePreview : Control
{
    private PointF2D[] _points = Array.Empty<PointF2D>();
    public int PointCount => _points.Length;
    public GesturePreview()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(20, 23, 28);
        ForeColor = Color.Gainsboro;
        Dock = DockStyle.Fill;
        MinimumSize = new Size(200, 140);
        AccessibleName = "İlk çizimin önizlemesi";
    }
    public void SetDrawing(IReadOnlyList<PointF2D>? points)
    {
        _points = points?.ToArray() ?? Array.Empty<PointF2D>();
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var text = new SolidBrush(ForeColor);
        if (_points.Length < 2) { e.Graphics.DrawString("İlk çizim burada kalacak.", Font, text, 12, 12); return; }
        e.Graphics.DrawString("İlk çizim • başlangıç yeşil nokta", Font, text, 10, 6);
        float minX = _points.Min(point => point.X), maxX = _points.Max(point => point.X);
        float minY = _points.Min(point => point.Y), maxY = _points.Max(point => point.Y);
        float width = Math.Max(1, maxX - minX), height = Math.Max(1, maxY - minY);
        float scale = Math.Min(Math.Max(1, ClientSize.Width - 40) / width, Math.Max(1, ClientSize.Height - 55) / height);
        float left = (ClientSize.Width - width * scale) / 2, top = 32 + (ClientSize.Height - 40 - height * scale) / 2;
        PointF[] display = _points.Select(point => new PointF(left + (point.X - minX) * scale, top + (point.Y - minY) * scale)).ToArray();
        using var pen = new Pen(Color.Cyan, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        GestureTraceRenderer.Draw(e.Graphics, _points, pen, point => new PointF(left + (point.X - minX) * scale, top + (point.Y - minY) * scale));
        using var start = new SolidBrush(Color.LimeGreen);
        e.Graphics.FillEllipse(start, display[0].X - 4, display[0].Y - 4, 8, 8);
    }
}
