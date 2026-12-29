#nullable enable
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed record RadialThemePalette(
    bool IsDark,
    Color ShadowRgb,
    int ShadowPeakAlpha,
    Color RingBody,
    Color EmptyWedgeOverlay,
    Color VeinPrimary,
    Color VeinSecondary,
    Color OuterContour,
    Color InnerRimLight,
    Color DividerHairline,
    Color CenterSeal,
    Color CenterSealHalo,
    Color CardinalWashOuter,
    Color CardinalWashInner,
    Color CardinalArc,
    Color CardinalMeniscus,
    Color ContextWashOuter,
    Color ContextWashInner,
    Color ContextArc,
    Color ContextMeniscus,
    Color EmptyHover,
    Color TextPassive,
    Color TextActive,
    Color CenterMuted,
    Color CenterActiveCardinal,
    Color CenterActiveContext,
    Color ContextDiamond,
    Color EmptyDot)
{
    // Koyu tema: Sıcak İs & Parşömen (Zırnık Safranı + Firuze Oksit)
    public static readonly RadialThemePalette Dark = new(
        IsDark: true,
        ShadowRgb: Color.FromArgb(10, 8, 6),
        ShadowPeakAlpha: 88,
        RingBody: Color.FromArgb(238, 27, 25, 23),
        EmptyWedgeOverlay: Color.FromArgb(140, 14, 13, 12),
        VeinPrimary: Color.FromArgb(16, 212, 163, 94),
        VeinSecondary: Color.FromArgb(12, 181, 128, 72),
        OuterContour: Color.FromArgb(215, 11, 10, 9),
        InnerRimLight: Color.FromArgb(38, 240, 234, 222),
        DividerHairline: Color.FromArgb(24, 240, 234, 222),
        CenterSeal: Color.FromArgb(242, 18, 17, 16),
        CenterSealHalo: Color.FromArgb(46, 0, 0, 0),
        CardinalWashOuter: Color.FromArgb(122, 212, 163, 94),
        CardinalWashInner: Color.FromArgb(52, 173, 107, 14),
        CardinalArc: Color.FromArgb(242, 242, 192, 87),
        CardinalMeniscus: Color.FromArgb(230, 242, 192, 87),
        ContextWashOuter: Color.FromArgb(118, 40, 142, 158),
        ContextWashInner: Color.FromArgb(48, 22, 95, 110),
        ContextArc: Color.FromArgb(238, 98, 194, 206),
        ContextMeniscus: Color.FromArgb(230, 98, 194, 206),
        EmptyHover: Color.FromArgb(36, 82, 97, 112),
        TextPassive: Color.FromArgb(228, 237, 232, 223),
        TextActive: Color.FromArgb(255, 250, 246, 238),
        CenterMuted: Color.FromArgb(175, 163, 157, 147),
        CenterActiveCardinal: Color.FromArgb(248, 242, 192, 87),
        CenterActiveContext: Color.FromArgb(248, 98, 194, 206),
        ContextDiamond: Color.FromArgb(215, 62, 178, 192),
        EmptyDot: Color.FromArgb(42, 240, 234, 222));

    // Açık tema: Aharlı Kâğıt & Demir-Mazı Mürekkebi
    public static readonly RadialThemePalette Light = new(
        IsDark: false,
        ShadowRgb: Color.FromArgb(29, 26, 22),
        ShadowPeakAlpha: 62,
        RingBody: Color.FromArgb(245, 251, 248, 241),
        EmptyWedgeOverlay: Color.FromArgb(145, 238, 231, 218),
        VeinPrimary: Color.FromArgb(22, 198, 151, 79),
        VeinSecondary: Color.FromArgb(16, 154, 123, 82),
        OuterContour: Color.FromArgb(92, 29, 26, 22),
        InnerRimLight: Color.FromArgb(165, 255, 255, 255),
        DividerHairline: Color.FromArgb(34, 29, 26, 22),
        CenterSeal: Color.FromArgb(248, 245, 239, 228),
        CenterSealHalo: Color.FromArgb(28, 29, 26, 22),
        CardinalWashOuter: Color.FromArgb(115, 212, 163, 94),
        CardinalWashInner: Color.FromArgb(52, 173, 107, 14),
        CardinalArc: Color.FromArgb(235, 154, 92, 8),
        CardinalMeniscus: Color.FromArgb(225, 154, 92, 8),
        ContextWashOuter: Color.FromArgb(105, 40, 142, 158),
        ContextWashInner: Color.FromArgb(42, 22, 95, 110),
        ContextArc: Color.FromArgb(235, 22, 95, 110),
        ContextMeniscus: Color.FromArgb(225, 22, 95, 110),
        EmptyHover: Color.FromArgb(30, 82, 97, 112),
        TextPassive: Color.FromArgb(235, 29, 26, 22),
        TextActive: Color.FromArgb(255, 18, 16, 14),
        CenterMuted: Color.FromArgb(165, 108, 98, 86),
        CenterActiveCardinal: Color.FromArgb(245, 138, 80, 6),
        CenterActiveContext: Color.FromArgb(245, 20, 85, 99),
        ContextDiamond: Color.FromArgb(220, 22, 95, 110),
        EmptyDot: Color.FromArgb(52, 29, 26, 22));

    public static RadialThemePalette Current => UiTheme.Dark ? Dark : Light;
}

/// <summary>
/// Merkez B ("Tek Mühür + Boya Hilali") Ebru halka menü overlay'i.
/// Odak çalmayan, kalıcı 32-bit premultiplied DIB + UpdateLayeredWindow +
/// ön-pişirilmiş Ebru damar katmanı ve yalnız geçiş anlarında çalışan 60 FPS zamanlayıcı (boşta %0 CPU).
/// </summary>
internal sealed class RadialRingOverlay : NativeWindow, IDisposable
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExTopMost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const uint SwHide = 0;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint UlwAlpha = 0x00000002;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private static readonly IntPtr HwndTopMost = new(-1);

    private const float BaseSizeDip = 384f;
    private const float OuterRadiusDip = 158f;
    private const float InnerRadiusDip = 52f;
    private const float CenterSealRadiusDip = 48f;
    private const float LabelRadiusDip = 107f;

    private const float RevealMs = 130f;
    private const float CrossfadeMs = 90f;
    private const float ConfirmMs = 100f;
    private const float CancelMs = 80f;

    private enum AnimKind { None, Reveal, Crossfade, ConfirmHide, CancelHide }

    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private int _widthPx;
    private int _heightPx;
    private float _scale = 1f;
    private int _x;
    private int _y;
    private bool _visible;
    private bool _disposed;

    // Ön-pişirilmiş statik halka yüzeyi (yalnız boyut/DPI/tema değişince yeniden çizilir)
    private Bitmap? _staticRingCache;
    private int _cachedW;
    private int _cachedH;
    private bool _cachedDarkTheme;

    // Animasyon durumu
    private readonly System.Windows.Forms.Timer _animTimer;
    private AnimKind _animKind = AnimKind.None;
    private long _animStartTick;
    private RadialSlotItem?[] _slots = new RadialSlotItem?[RadialCompassBuilder.SlotCount];
    private int _activeSlot = -1;
    private int _prevSlot = -1;
    private string _headerText = "Radial Menu";

    public RadialRingOverlay()
    {
        EnsureSurface(384, 384, 1f);
        var cp = new CreateParams
        {
            Caption = "",
            X = 0,
            Y = 0,
            Width = _widthPx,
            Height = _heightPx,
            Style = WsPopup,
            ExStyle = WsExLayered | WsExTransparent | WsExTopMost | WsExToolWindow | WsExNoActivate
        };
        CreateHandle(cp);

        _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _animTimer.Tick += AnimTimer_Tick;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate)
        {
            m.Result = (IntPtr)MaNoActivate;
            return;
        }
        base.WndProc(ref m);
    }

    public float CurrentDpiScale => _scale;

    public void PositionNear(Point anchorScreenPt)
    {
        var screen = Screen.FromPoint(anchorScreenPt);
        var work = screen.WorkingArea;

        float scale = 1f;
        try
        {
            uint dpi = GetDpiForMonitorSafe(screen);
            if (dpi >= 72 && dpi <= 480)
                scale = dpi / 96f;
        }
        catch { }

        int sizePx = Math.Max(260, (int)MathF.Round(BaseSizeDip * scale));
        EnsureSurface(sizePx, sizePx, scale);

        int margin = (int)MathF.Round(12f * scale);
        int left = anchorScreenPt.X - _widthPx / 2;
        int top = anchorScreenPt.Y - _heightPx / 2;

        int minX = work.Left + margin;
        int maxX = Math.Max(minX, work.Right - _widthPx - margin);
        int minY = work.Top + margin;
        int maxY = Math.Max(minY, work.Bottom - _heightPx - margin);

        _x = Math.Clamp(left, minX, maxX);
        _y = Math.Clamp(top, minY, maxY);
    }

    public void OpenAndRender(RadialSlotItem?[] slots, int activeSlot, string headerText)
    {
        if (_disposed) return;
        _slots = CopySlots(slots);
        _activeSlot = activeSlot;
        _prevSlot = -1;
        _headerText = headerText ?? "Radial Menu";
        _animKind = AnimKind.Reveal;
        _animStartTick = Environment.TickCount64;
        DrawFrame(masterAlpha: 0.25f, ringScale: 0.92f, activeWeight: 1f, prevWeight: 0f, confirmExpandDip: 0f);
        _animTimer.Start();
    }

    public void UpdateSelection(RadialSlotItem?[] slots, int activeSlot, string headerText)
    {
        if (_disposed) return;
        _slots = CopySlots(slots);
        _headerText = headerText ?? "Radial Menu";
        if (activeSlot == _activeSlot)
            return;

        _prevSlot = _activeSlot;
        _activeSlot = activeSlot;
        if (_animKind == AnimKind.Reveal)
            return; // Açılış animasyonu sırasında seçimi anında yansıtır

        _animKind = AnimKind.Crossfade;
        _animStartTick = Environment.TickCount64;
        DrawFrame(masterAlpha: 1f, ringScale: 1f, activeWeight: 0.22f, prevWeight: 0.78f, confirmExpandDip: 0f);
        _animTimer.Start();
    }

    public void Render(RadialSlotItem?[] slots, int activeSlot, string headerText)
    {
        if (_disposed) return;
        _animTimer.Stop();
        _animKind = AnimKind.None;
        _slots = CopySlots(slots);
        _activeSlot = activeSlot;
        _prevSlot = -1;
        _headerText = headerText ?? "Radial Menu";
        DrawFrame(masterAlpha: 1f, ringScale: 1f, activeWeight: 1f, prevWeight: 0f, confirmExpandDip: 0f);
    }

    public void PlayConfirmAndHide(int confirmedSlot)
    {
        if (_disposed || !_visible) { HideOverlay(); return; }
        _prevSlot = -1;
        _activeSlot = confirmedSlot;
        _animKind = AnimKind.ConfirmHide;
        _animStartTick = Environment.TickCount64;
        _animTimer.Start();
    }

    public void PlayCancelAndHide()
    {
        if (_disposed || !_visible) { HideOverlay(); return; }
        _animKind = AnimKind.CancelHide;
        _animStartTick = Environment.TickCount64;
        _animTimer.Start();
    }

    public void HideOverlay()
    {
        _animTimer.Stop();
        _animKind = AnimKind.None;
        if (_disposed || !_visible || Handle == IntPtr.Zero) return;
        _visible = false;
        ShowWindow(Handle, SwHide);
    }

    private void AnimTimer_Tick(object? sender, EventArgs e)
    {
        if (_disposed || _animKind == AnimKind.None)
        {
            _animTimer.Stop();
            return;
        }

        float elapsed = Math.Max(0f, Environment.TickCount64 - _animStartTick);
        switch (_animKind)
        {
            case AnimKind.Reveal:
            {
                float t = Math.Clamp(elapsed / RevealMs, 0f, 1f);
                float ease = 1f - MathF.Pow(1f - t, 4f); // EaseOutQuart (kitre sönümlemesi)
                DrawFrame(masterAlpha: ease, ringScale: 0.92f + 0.08f * ease, activeWeight: 1f, prevWeight: 0f, confirmExpandDip: 0f);
                if (t >= 1f) { _animKind = AnimKind.None; _animTimer.Stop(); }
                break;
            }
            case AnimKind.Crossfade:
            {
                float t = Math.Clamp(elapsed / CrossfadeMs, 0f, 1f);
                float ease = 1f - MathF.Pow(1f - t, 3f); // EaseOutCubic
                DrawFrame(masterAlpha: 1f, ringScale: 1f, activeWeight: ease, prevWeight: 1f - ease, confirmExpandDip: 0f);
                if (t >= 1f) { _prevSlot = -1; _animKind = AnimKind.None; _animTimer.Stop(); }
                break;
            }
            case AnimKind.ConfirmHide:
            {
                float t = Math.Clamp(elapsed / ConfirmMs, 0f, 1f);
                float ease = 1f - MathF.Pow(1f - t, 3f);
                float alpha = Math.Clamp(1f - ease, 0f, 1f);
                DrawFrame(masterAlpha: alpha, ringScale: 1f, activeWeight: 1f, prevWeight: 0f, confirmExpandDip: 4f * ease, confirmFadingOthers: ease);
                if (t >= 1f) HideOverlay();
                break;
            }
            case AnimKind.CancelHide:
            {
                float t = Math.Clamp(elapsed / CancelMs, 0f, 1f);
                float ease = 1f - (1f - t) * (1f - t); // EaseOutQuad
                float alpha = Math.Clamp(1f - ease, 0f, 1f);
                DrawFrame(masterAlpha: alpha, ringScale: 1f - 0.04f * ease, activeWeight: 1f, prevWeight: 0f, confirmExpandDip: 0f);
                if (t >= 1f) HideOverlay();
                break;
            }
        }
    }

    private void DrawFrame(float masterAlpha, float ringScale, float activeWeight, float prevWeight, float confirmExpandDip, float confirmFadingOthers = 0f)
    {
        if (_disposed || Handle == IntPtr.Zero || _memDc == IntPtr.Zero) return;

        var palette = RadialThemePalette.Current;
        EnsureStaticRingCache(palette);

        using (var g = Graphics.FromHdc(_memDc))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = Math.Abs(ringScale - 1f) < 0.001f ? InterpolationMode.NearestNeighbor : InterpolationMode.Bilinear;
            // Premultiplied alpha yüzeyde ClearType siyah hale üretir; AntiAliasGridFit zorunludur.
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            float cx = _widthPx / 2f;
            float cy = _heightPx / 2f;
            float outerR = OuterRadiusDip * _scale;
            float innerR = InnerRadiusDip * _scale;
            float sealR = CenterSealRadiusDip * _scale;

            if (Math.Abs(ringScale - 1f) >= 0.001f)
            {
                g.TranslateTransform(cx, cy);
                g.ScaleTransform(ringScale, ringScale);
                g.TranslateTransform(-cx, -cy);
            }

            // 1. Ön-pişirilmiş statik halka + Ebru damarları + çift kenar + tek merkez mührü
            if (_staticRingCache != null)
            {
                if (masterAlpha >= 0.995f && confirmFadingOthers <= 0.001f)
                {
                    g.DrawImageUnscaled(_staticRingCache, 0, 0);
                }
                else
                {
                    float baseA = masterAlpha * (1f - 0.35f * confirmFadingOthers);
                    using var attrs = CreateAlphaAttributes(baseA);
                    g.DrawImage(_staticRingCache, new Rectangle(0, 0, _widthPx, _heightPx), 0, 0, _widthPx, _heightPx, GraphicsUnit.Pixel, attrs);
                }
            }

            // 2. Boş dilimleri sakinleştir (metinsiz/kutusuz, hafif geri çekilmiş)
            for (int i = 0; i < RadialCompassBuilder.SlotCount; i++)
            {
                if (_slots[i] != null) continue;
                using var wp = BuildWedgePath(cx, cy, innerR, outerR - 0.8f * _scale, i);
                using var emptyBrush = new SolidBrush(ScaleAlpha(palette.EmptyWedgeOverlay, masterAlpha * (1f - confirmFadingOthers)));
                g.FillPath(emptyBrush, wp);
            }

            // 3. Aktif ve önceki dilim boya taşması + dış yay + Merkez B boya hilali
            if (_prevSlot >= 0 && _prevSlot < RadialCompassBuilder.SlotCount && prevWeight > 0.01f)
                DrawSlotHighlight(g, palette, cx, cy, innerR, outerR, sealR, _prevSlot, prevWeight * masterAlpha, 0f);

            if (_activeSlot >= 0 && _activeSlot < RadialCompassBuilder.SlotCount && activeWeight > 0.01f)
                DrawSlotHighlight(g, palette, cx, cy, innerR, outerR, sealR, _activeSlot, activeWeight * masterAlpha, confirmExpandDip * _scale);

            // 4. Etiketler, context elması (◇) ve boş slot noktaları (0° yatay sabit)
            DrawLabelsAndMarkers(g, palette, cx, cy, outerR, masterAlpha, confirmFadingOthers);

            // 5. Merkez mühür metni (yalnız aktif başlık + alt etiket veya bağlam adı)
            DrawCenterSealText(g, palette, cx, cy, sealR, masterAlpha);
        }

        CommitLayered((byte)Math.Clamp(MathF.Round(masterAlpha * 255f), 0, 255));
    }

    private void DrawSlotHighlight(
        Graphics g,
        RadialThemePalette p,
        float cx,
        float cy,
        float innerR,
        float outerR,
        float sealR,
        int slot,
        float weight,
        float arcExpandPx)
    {
        if (weight <= 0.01f) return;
        var item = slot < _slots.Length ? _slots[slot] : null;
        float startAngle = slot * 45f - 112.5f;

        if (item == null)
        {
            using var wp = BuildWedgePath(cx, cy, innerR, outerR, slot);
            using var eb = new SolidBrush(ScaleAlpha(p.EmptyHover, weight));
            g.FillPath(eb, wp);
            return;
        }

        bool isContext = item.IsContextSlot;
        Color washOuter = isContext ? p.ContextWashOuter : p.CardinalWashOuter;
        Color washInner = isContext ? p.ContextWashInner : p.CardinalWashInner;
        Color arcColor = isContext ? p.ContextArc : p.CardinalArc;
        Color meniscusColor = isContext ? p.ContextMeniscus : p.CardinalMeniscus;

        // Dilim içi merkezden dışa sıcak/firuze boya yıkaması
        using (var wedgePath = BuildWedgePath(cx, cy, innerR, outerR + arcExpandPx * 0.35f, slot))
        using (var grad = new LinearGradientBrush(
            PointAtAngle(cx, cy, innerR, slot * 45f - 90f),
            PointAtAngle(cx, cy, outerR + arcExpandPx * 0.35f, slot * 45f - 90f),
            ScaleAlpha(washInner, weight),
            ScaleAlpha(washOuter, weight)))
        {
            g.FillPath(grad, wedgePath);
        }

        // Dış kenarda mühür yayı (3 DIP, onayda hafif dışa açılır)
        float arcR = outerR + arcExpandPx;
        using (var arcPen = new Pen(ScaleAlpha(arcColor, weight), Math.Max(2f, 3f * _scale)))
        {
            arcPen.StartCap = LineCap.Round;
            arcPen.EndCap = LineCap.Round;
            g.DrawArc(arcPen, cx - arcR, cy - arcR, arcR * 2f, arcR * 2f, startAngle + 1.2f, 42.6f);
        }

        // Merkez B: Tek mühürün yalnız aktif tarafında zarif 56° boya hilali (meniscus)
        DrawCenterMeniscus(g, cx, cy, sealR, slot * 45f - 90f, ScaleAlpha(meniscusColor, weight));
    }

    private void DrawCenterMeniscus(Graphics g, float cx, float cy, float sealR, float centerAngleDeg, Color color)
    {
        const float halfSpanDeg = 28f; // toplam 56°
        const int steps = 16;
        float peakThick = 3.2f * _scale;
        float baseR = sealR - 0.6f * _scale;

        var outerPts = new PointF[steps + 1];
        var innerPts = new PointF[steps + 1];
        for (int i = 0; i <= steps; i++)
        {
            float u = i / (float)steps;
            float angleDeg = centerAngleDeg - halfSpanDeg + u * (halfSpanDeg * 2f);
            float rad = angleDeg * MathF.PI / 180f;
            // Smooth sin profile -> uçlara doğru organik incelen hilal
            float thickness = MathF.Sin(u * MathF.PI) * peakThick;
            float rOut = baseR + thickness * 0.65f;
            float rIn = baseR - thickness * 0.35f;
            outerPts[i] = new PointF(cx + MathF.Cos(rad) * rOut, cy + MathF.Sin(rad) * rOut);
            innerPts[steps - i] = new PointF(cx + MathF.Cos(rad) * rIn, cy + MathF.Sin(rad) * rIn);
        }

        using var path = new GraphicsPath();
        path.AddCurve(outerPts, 0.45f);
        path.AddCurve(innerPts, 0.45f);
        path.CloseFigure();
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    private void DrawLabelsAndMarkers(Graphics g, RadialThemePalette p, float cx, float cy, float outerR, float masterAlpha, float confirmFadingOthers)
    {
        float labelR = LabelRadiusDip * _scale;
        float labelW = 92f * _scale;
        float labelH = 34f * _scale;

        using var fontPassive = new Font("Segoe UI", 11.5f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fontActive = new Font("Segoe UI", 12.0f * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var sf = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter
        };

        for (int i = 0; i < RadialCompassBuilder.SlotCount; i++)
        {
            bool isActive = i == _activeSlot;
            float itemFade = isActive ? masterAlpha : masterAlpha * Math.Clamp(1f - confirmFadingOthers * 1.4f, 0f, 1f);
            if (itemFade <= 0.01f) continue;

            double rad = (i * 45.0 - 90.0) * Math.PI / 180.0;
            float cos = (float)Math.Cos(rad);
            float sin = (float)Math.Sin(rad);
            var item = _slots[i];

            if (item == null)
            {
                // Boş slot: kutu yok, metin yok; yalnız dışa yakın sakin nokta
                float dotR = outerR - 10f * _scale;
                float ds = 2.6f * _scale;
                using var emptyDotBrush = new SolidBrush(ScaleAlpha(p.EmptyDot, itemFade));
                g.FillEllipse(emptyDotBrush, cx + cos * dotR - ds / 2f, cy + sin * dotR - ds / 2f, ds, ds);
                continue;
            }

            float lx = cx + cos * labelR;
            float ly = cy + sin * labelR;
            var rect = new RectangleF(lx - labelW / 2f, ly - labelH / 2f, labelW, labelH);

            string title = item.Title.Length > 20 ? item.Title[..19] + "…" : item.Title;
            using (var tb = new SolidBrush(ScaleAlpha(isActive ? p.TextActive : p.TextPassive, itemFade)))
                g.DrawString(title, isActive ? fontActive : fontPassive, tb, rect, sf);

            if (item.IsContextSlot)
            {
                // Uygulama bağlam slotu: ince Firuze Oksit mikro-elmas (◇)
                float d = 2.5f * _scale;
                float dy = ly - 15f * _scale;
                var pts = new[]
                {
                    new PointF(lx, dy - d),
                    new PointF(lx + d, dy),
                    new PointF(lx, dy + d),
                    new PointF(lx - d, dy)
                };
                using var db = new SolidBrush(ScaleAlpha(p.ContextDiamond, itemFade));
                g.FillPolygon(db, pts);
            }
        }
    }

    private void DrawCenterSealText(Graphics g, RadialThemePalette p, float cx, float cy, float sealR, float masterAlpha)
    {
        var activeItem = _activeSlot >= 0 && _activeSlot < _slots.Length ? _slots[_activeSlot] : null;
        string primary = activeItem != null ? activeItem.Title : _headerText;
        string? subtitle = activeItem != null ? (activeItem.IsContextSlot ? "Uygulama" : "Sabit") : null;

        if (string.IsNullOrWhiteSpace(primary)) return;
        if (primary.Length > 18) primary = primary[..17] + "…";

        Color primaryColor = activeItem == null
            ? p.CenterMuted
            : (activeItem.IsContextSlot ? p.CenterActiveContext : p.CenterActiveCardinal);

        using var sf = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter
        };
        float boxW = sealR * 1.72f;

        if (subtitle != null)
        {
            using var pFont = new Font("Segoe UI", 10.8f * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sFont = new Font("Segoe UI", 9.0f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
            using var pBrush = new SolidBrush(ScaleAlpha(primaryColor, masterAlpha));
            using var sBrush = new SolidBrush(ScaleAlpha(p.CenterMuted, masterAlpha));
            g.DrawString(primary, pFont, pBrush, new RectangleF(cx - boxW / 2f, cy - 17f * _scale, boxW, 24f * _scale), sf);
            g.DrawString(subtitle, sFont, sBrush, new RectangleF(cx - boxW / 2f, cy + 5f * _scale, boxW, 14f * _scale), sf);
        }
        else
        {
            using var pFont = new Font("Segoe UI", 10.4f * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
            using var pBrush = new SolidBrush(ScaleAlpha(primaryColor, masterAlpha));
            g.DrawString(primary, pFont, pBrush, new RectangleF(cx - boxW / 2f, cy - 16f * _scale, boxW, 32f * _scale), sf);
        }
    }

    private void EnsureStaticRingCache(RadialThemePalette p)
    {
        if (_staticRingCache != null && _cachedW == _widthPx && _cachedH == _heightPx && _cachedDarkTheme == p.IsDark)
            return;

        _staticRingCache?.Dispose();
        _cachedW = _widthPx;
        _cachedH = _heightPx;
        _cachedDarkTheme = p.IsDark;

        var bmp = new Bitmap(_widthPx, _heightPx, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float cx = _widthPx / 2f;
            float cy = _heightPx / 2f;
            float outerR = OuterRadiusDip * _scale;
            float innerR = InnerRadiusDip * _scale;
            float sealR = CenterSealRadiusDip * _scale;

            // Dış yumuşak gölge (beyaz belge üstünde halkayı temiz ayırır)
            for (int step = 6; step >= 1; step--)
            {
                float expand = step * 2.1f * _scale;
                float t = 1f - (step - 1) / 6f;
                int a = (int)MathF.Round(p.ShadowPeakAlpha * (t * t) * 0.24f);
                using var shadowBrush = new SolidBrush(Color.FromArgb(a, p.ShadowRgb));
                float r = outerR + expand;
                g.FillEllipse(shadowBrush, cx - r, cy - r + 1.5f * _scale, r * 2f, r * 2f);
            }

            // Halka gövdesi + içine kırpılmış organik yumuşak Ebru damarları
            using (var ringPath = new GraphicsPath(FillMode.Alternate))
            {
                ringPath.AddEllipse(cx - outerR, cy - outerR, outerR * 2f, outerR * 2f);
                ringPath.AddEllipse(cx - innerR, cy - innerR, innerR * 2f, innerR * 2f);

                using (var bodyBrush = new SolidBrush(p.RingBody))
                    g.FillPath(bodyBrush, ringPath);

                var prevClip = g.Clip;
                g.SetClip(ringPath);
                DrawPrebakedEbruVeins(g, p, cx, cy, outerR);
                g.Clip = prevClip;
            }

            // 8 yüzen ayırıcı çizgi (inner+7 ile outer-7 arasında nefes alan)
            using (var divPen = new Pen(p.DividerHairline, Math.Max(1f, 1f * _scale)))
            {
                float r0 = innerR + 7f * _scale;
                float r1 = outerR - 7f * _scale;
                for (int i = 0; i < RadialCompassBuilder.SlotCount; i++)
                {
                    double rad = (i * 45.0 - 112.5) * Math.PI / 180.0;
                    float cos = (float)Math.Cos(rad);
                    float sin = (float)Math.Sin(rad);
                    g.DrawLine(divPen, cx + cos * r0, cy + sin * r0, cx + cos * r1, cy + sin * r1);
                }
            }

            // Çift-kontrast dış sınır (koyu kontur + hemen içinde ince parşömen/ışık cetveli)
            using (var outerPen = new Pen(p.OuterContour, Math.Max(1.1f, 1.25f * _scale)))
                g.DrawEllipse(outerPen, cx - outerR, cy - outerR, outerR * 2f, outerR * 2f);
            float rimR = outerR - 1.2f * _scale;
            using (var rimPen = new Pen(p.InnerRimLight, Math.Max(1f, 1f * _scale)))
                g.DrawEllipse(rimPen, cx - rimR, cy - rimR, rimR * 2f, rimR * 2f);

            // Merkez B: Tek, düz, çerçevesiz sakin merkez mührü (sıfır iç içe halka!)
            using (var haloBrush = new SolidBrush(p.CenterSealHalo))
            {
                float hr = sealR + 2f * _scale;
                g.FillEllipse(haloBrush, cx - hr, cy - hr + 0.8f * _scale, hr * 2f, hr * 2f);
            }
            using (var sealBrush = new SolidBrush(p.CenterSeal))
                g.FillEllipse(sealBrush, cx - sealR, cy - sealR, sealR * 2f, sealR * 2f);
        }
        _staticRingCache = bmp;
    }

    private void DrawPrebakedEbruVeins(Graphics g, RadialThemePalette p, float cx, float cy, float outerR)
    {
        // Yumuşak, sakin, düşük opaklıklı kitre akışı şeritleri (gözü yormaz, doku derinliği verir)
        float s = outerR;
        using var penA = new Pen(p.VeinPrimary, 18f * _scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var penB = new Pen(p.VeinSecondary, 11f * _scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var penC = new Pen(p.VeinPrimary, 6f * _scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };

        g.DrawBezier(penA,
            new PointF(cx - s * 1.1f, cy - s * 0.45f),
            new PointF(cx - s * 0.35f, cy - s * 0.95f),
            new PointF(cx + s * 0.25f, cy - s * 0.15f),
            new PointF(cx + s * 1.1f, cy - s * 0.55f));

        g.DrawBezier(penB,
            new PointF(cx - s * 1.05f, cy + s * 0.38f),
            new PointF(cx - s * 0.2f, cy + s * 0.08f),
            new PointF(cx + s * 0.32f, cy + s * 0.92f),
            new PointF(cx + s * 1.08f, cy + s * 0.25f));

        g.DrawBezier(penC,
            new PointF(cx - s * 0.85f, cy - s * 0.78f),
            new PointF(cx - s * 0.18f, cy - s * 0.42f),
            new PointF(cx + s * 0.45f, cy + s * 0.58f),
            new PointF(cx + s * 0.88f, cy + s * 0.82f));

        g.DrawBezier(penC,
            new PointF(cx - s * 0.75f, cy + s * 0.88f),
            new PointF(cx - s * 0.05f, cy + s * 0.48f),
            new PointF(cx + s * 0.18f, cy - s * 0.65f),
            new PointF(cx + s * 0.72f, cy - s * 0.92f));
    }

    private static GraphicsPath BuildWedgePath(float cx, float cy, float innerR, float outerR, int slot)
    {
        float startAngle = slot * 45f - 112.5f;
        var path = new GraphicsPath();
        path.AddArc(cx - outerR, cy - outerR, outerR * 2f, outerR * 2f, startAngle, 45f);
        path.AddArc(cx - innerR, cy - innerR, innerR * 2f, innerR * 2f, startAngle + 45f, -45f);
        path.CloseFigure();
        return path;
    }

    private static PointF PointAtAngle(float cx, float cy, float radius, float angleDeg)
    {
        float rad = angleDeg * MathF.PI / 180f;
        return new PointF(cx + MathF.Cos(rad) * radius, cy + MathF.Sin(rad) * radius);
    }

    private static Color ScaleAlpha(Color c, float factor)
        => Color.FromArgb(Math.Clamp((int)MathF.Round(c.A * factor), 0, 255), c.R, c.G, c.B);

    private static ImageAttributes CreateAlphaAttributes(float alpha)
    {
        var matrix = new ColorMatrix { Matrix33 = Math.Clamp(alpha, 0f, 1f) };
        var attrs = new ImageAttributes();
        attrs.SetColorMatrix(matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
        return attrs;
    }

    private static RadialSlotItem?[] CopySlots(RadialSlotItem?[]? src)
    {
        var copy = new RadialSlotItem?[RadialCompassBuilder.SlotCount];
        if (src != null)
            Array.Copy(src, copy, Math.Min(src.Length, RadialCompassBuilder.SlotCount));
        return copy;
    }

    private void CommitLayered(byte sourceAlpha)
    {
        if (_disposed || Handle == IntPtr.Zero) return;

        if (!_visible)
        {
            SetWindowPos(Handle, HwndTopMost, _x, _y, _widthPx, _heightPx, SwpNoActivate | SwpShowWindow);
            _visible = true;
        }

        IntPtr screenDc = Win32SharedNative.GetDC(IntPtr.Zero);
        try
        {
            var ptDst = new PointStruct { x = _x, y = _y };
            var size = new SizeStruct { cx = _widthPx, cy = _heightPx };
            var ptSrc = new PointStruct { x = 0, y = 0 };
            var blend = new BlendFunction { BlendOp = AcSrcOver, BlendFlags = 0, SourceConstantAlpha = sourceAlpha, AlphaFormat = AcSrcAlpha };
            UpdateLayeredWindow(Handle, screenDc, ref ptDst, ref size, _memDc, ref ptSrc, 0, ref blend, UlwAlpha);
        }
        finally
        {
            if (screenDc != IntPtr.Zero) Win32SharedNative.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void EnsureSurface(int widthPx, int heightPx, float scale)
    {
        _scale = scale;
        if (_dibBitmap != IntPtr.Zero && _widthPx == widthPx && _heightPx == heightPx)
            return;

        ReleaseSurface();
        _widthPx = widthPx;
        _heightPx = heightPx;

        IntPtr screenDc = Win32SharedNative.GetDC(IntPtr.Zero);
        try
        {
            _memDc = Win32SharedNative.CreateCompatibleDC(screenDc);
            var bmi = new BitmapInfo
            {
                bmiHeader = new BitmapInfoHeader
                {
                    biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    biWidth = widthPx,
                    biHeight = -heightPx,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };
            _dibBitmap = CreateDIBSection(_memDc, ref bmi, 0, out _, IntPtr.Zero, 0);
            if (_dibBitmap != IntPtr.Zero)
                _oldBitmap = Win32SharedNative.SelectObject(_memDc, _dibBitmap);
        }
        finally
        {
            if (screenDc != IntPtr.Zero) Win32SharedNative.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseSurface()
    {
        if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero)
            Win32SharedNative.SelectObject(_memDc, _oldBitmap);
        if (_dibBitmap != IntPtr.Zero)
        {
            DeleteObject(_dibBitmap);
            _dibBitmap = IntPtr.Zero;
        }
        _oldBitmap = IntPtr.Zero;
        if (_memDc != IntPtr.Zero)
        {
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
    }

    private static uint GetDpiForMonitorSafe(Screen screen)
    {
        var pt = new PointStruct { x = screen.Bounds.Left + screen.Bounds.Width / 2, y = screen.Bounds.Top + screen.Bounds.Height / 2 };
        IntPtr mon = MonitorFromPoint(pt, 2);
        if (mon != IntPtr.Zero && Win32SharedNative.GetDpiForMonitor(mon, 0, out uint dpiX, out _) == 0)
            return dpiX;
        return 96;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _animTimer.Stop();
        _animTimer.Dispose();
        HideOverlay();
        _staticRingCache?.Dispose();
        _staticRingCache = null;
        ReleaseSurface();
        if (Handle != IntPtr.Zero)
            DestroyHandle();
    }

    [StructLayout(LayoutKind.Sequential)] private struct PointStruct { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct SizeStruct { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public BitmapInfoHeader bmiHeader; public uint bmiColors; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObj);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hDc, ref BitmapInfo pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr hdcDst, ref PointStruct pptDst, ref SizeStruct psize, IntPtr hdcSrc, ref PointStruct pptSrc, uint crKey, ref BlendFunction pblend, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, uint nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(PointStruct pt, uint dwFlags);
}
