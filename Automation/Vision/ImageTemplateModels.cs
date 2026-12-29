using System.Drawing;
using System.Text.Json.Serialization;

namespace CustomTouchpad;

/// <summary>
/// Pencere boyutuna göre [0..1] normalize edilmiş dikdörtgen koordinatları.
/// </summary>
public sealed record NormalizedRect(double X, double Y, double Width, double Height)
{
    public Rectangle ToPixelRect(Rectangle container)
    {
        if (container.Width <= 0 || container.Height <= 0)
            return Rectangle.Empty;

        int x = container.X + (int)Math.Round(X * container.Width);
        int y = container.Y + (int)Math.Round(Y * container.Height);
        int w = Math.Max(1, (int)Math.Round(Width * container.Width));
        int h = Math.Max(1, (int)Math.Round(Height * container.Height));
        var raw = new Rectangle(x, y, w, h);
        return Rectangle.Intersect(raw, container);
    }

    public static NormalizedRect FromPixelRect(Rectangle localRect, int containerWidth, int containerHeight)
    {
        if (containerWidth <= 0 || containerHeight <= 0)
            return new NormalizedRect(0, 0, 1, 1);

        return new NormalizedRect(
            Math.Clamp(localRect.X / (double)containerWidth, 0, 1),
            Math.Clamp(localRect.Y / (double)containerHeight, 0, 1),
            Math.Clamp(localRect.Width / (double)containerWidth, 0, 1),
            Math.Clamp(localRect.Height / (double)containerHeight, 0, 1));
    }
}

/// <summary>
/// Pencere boyut değişiminde butonun en yakın kenarlara piksel uzaklığı ankrajı.
/// </summary>
public sealed record TemplateAnchor(
    string HorizontalEdge,
    int HorizontalMarginPx,
    string VerticalEdge,
    int VerticalMarginPx)
{
    public Point PredictTopLeft(Rectangle container, int buttonWidth, int buttonHeight)
    {
        int x = string.Equals(HorizontalEdge, "Right", StringComparison.OrdinalIgnoreCase)
            ? container.Right - HorizontalMarginPx - buttonWidth
            : container.Left + HorizontalMarginPx;

        int y = string.Equals(VerticalEdge, "Bottom", StringComparison.OrdinalIgnoreCase)
            ? container.Bottom - VerticalMarginPx - buttonHeight
            : container.Top + VerticalMarginPx;

        return new Point(x, y);
    }

    public static TemplateAnchor FromLocalRect(Rectangle localRect, int containerWidth, int containerHeight)
    {
        int leftMargin = Math.Max(0, localRect.Left);
        int rightMargin = Math.Max(0, containerWidth - localRect.Right);
        int topMargin = Math.Max(0, localRect.Top);
        int bottomMargin = Math.Max(0, containerHeight - localRect.Bottom);

        string hEdge = rightMargin < leftMargin ? "Right" : "Left";
        int hMargin = rightMargin < leftMargin ? rightMargin : leftMargin;

        string vEdge = bottomMargin < topMargin ? "Bottom" : "Top";
        int vMargin = bottomMargin < topMargin ? bottomMargin : topMargin;

        return new TemplateAnchor(hEdge, hMargin, vEdge, vMargin);
    }
}

/// <summary>
/// Şablon butonun yakalandığı andaki geometrisi, tıklama ofseti, oransal konumu ve ankrajı.
/// </summary>
public sealed record TemplateGeometry(
    int ButtonWidth,
    int ButtonHeight,
    double ClickOffsetRatioX,
    double ClickOffsetRatioY,
    int CaptureWindowWidth,
    int CaptureWindowHeight,
    float CaptureDpiScale,
    NormalizedRect WindowRatioRect,
    TemplateAnchor Anchor)
{
    public Point ComputeClickPoint(Rectangle bounds)
    {
        double rx = double.IsFinite(ClickOffsetRatioX) ? Math.Clamp(ClickOffsetRatioX, 0, 1) : 0.5;
        double ry = double.IsFinite(ClickOffsetRatioY) ? Math.Clamp(ClickOffsetRatioY, 0, 1) : 0.5;
        int x = bounds.X + (int)Math.Round(rx * Math.Max(0, bounds.Width - 1));
        int y = bounds.Y + (int)Math.Round(ry * Math.Max(0, bounds.Height - 1));
        return new Point(x, y);
    }
}

/// <summary>
/// Butonun 5 bölgesindeki (4 köşe + merkez) BT.601 Cb/Cr renk özeti.
/// </summary>
public sealed record ColorRegionSummary(float[] Cb, float[] Cr, float MeanChroma);

/// <summary>
/// Şablonun mahremiyet, bağlam önizlemesi ve yapısal kenar parmak izi bilgileri.
/// </summary>
public sealed record TemplateContext(
    bool Censored,
    string? ContextPngFile,
    string? PreviewPngFile,
    ulong StructuralEdgeHash8x8,
    ColorRegionSummary ColorRegions5);

/// <summary>
/// Şablona ait bir buton görsel varyantı.
/// </summary>
public sealed record TemplateVariant(
    string Id,
    string PngFile,
    string? MaskFile,
    int Width,
    int Height);

/// <summary>
/// Eşleştirme güvenlik kapıları ve filtre ayarları.
/// </summary>
public sealed record MatchingPolicy
{
    public double MinScore { get; init; } = 0.86;
    public double MinLumaStdDev { get; init; } = 8.0;
    public double MinSecondBestMargin { get; init; } = 0.06;
    public bool EnableColorGate { get; init; } = true;
    public double MaxColorDelta { get; init; } = 24.0;
    public bool EnableClearTypeFilter { get; init; } = false;
    public bool ThemeInvariant { get; init; } = false;
    public bool EnableMultiScale { get; init; } = false;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IgnoreBadgeCorners { get; init; } = false;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SearchScopeMode
{
    ActiveWindow,
    VirtualDesktop,
    Quadrant,
    CustomRatioRect,
    UiaContainerRoi
}

public sealed record SearchScopePolicy
{
    public SearchScopeMode Mode { get; init; } = SearchScopeMode.ActiveWindow;
    public string? Quadrant { get; init; }
    public NormalizedRect? CustomRatioRect { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Rectangle? ContainerPixelRect { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DisambiguationMode
{
    NearestToAnchor,
    FailOnAmbiguous,
    HighestScore,
    TopMost,
    BottomMost,
    LeftMost,
    RightMost
}

public sealed record DisambiguationPolicy
{
    public DisambiguationMode Mode { get; init; } = DisambiguationMode.NearestToAnchor;
    public double TieMargin { get; init; } = 0.04;
}

/// <summary>
/// Diskte saklanan görsel buton şablonu (şema v1).
/// </summary>
public sealed record ImageTemplate
{
    public int SchemaVersion { get; init; } = 1;
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
    public string? AppHint { get; init; }
    public TemplateGeometry Geometry { get; init; } = null!;
    public TemplateContext Context { get; init; } = null!;
    public IReadOnlyList<TemplateVariant> Variants { get; init; } = Array.Empty<TemplateVariant>();
    public MatchingPolicy Matching { get; init; } = new();
    public SearchScopePolicy SearchScope { get; init; } = new();
    public DisambiguationPolicy Disambiguation { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AppWindowState? RecordedWindowState { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MatchStage
{
    None,
    LastKnown,
    NearestEdgeAnchor,
    WindowRatio,
    PyramidCoarseToFine,
    MultiScale
}

public sealed record MatchCandidate(
    Rectangle LocalBounds,
    Rectangle ScreenBounds,
    Point ClickPoint,
    double Score,
    double ColorDelta,
    double AnchorDistancePx,
    int EdgeHashHamming);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MatchOutcome
{
    NotFound,
    Found,
    Ambiguous,
    InvalidScope,
    InvalidTemplate
}

public sealed record MatchDiagnosticResult(
    bool Found,
    string Reason,
    MatchStage Stage,
    double ElapsedMs,
    double BestScore,
    double SecondBestScore,
    double SecondBestMargin,
    MatchCandidate? Match,
    IReadOnlyList<MatchCandidate> Candidates,
    MatchOutcome Outcome = MatchOutcome.NotFound);
