#nullable enable
using System;

namespace CustomTouchpad;

public enum SliderOrientation
{
    Horizontal,
    Vertical
}

public enum SliderBackendHint
{
    Auto,
    WasapiAppVolume,
    UiaRangeValue,
    PointerDrag,
    KeyboardStep
}

public enum SliderActionMode
{
    SetAbsolute,
    AdjustRelative,
    LiveRail
}

public enum AnchorEdge
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

public sealed record UiaSliderLocator(
    string? AutomationId,
    string? Name,
    string ControlType,
    bool IsNeighborAnchor,
    double OffsetStartXDip,
    double OffsetStartYDip,
    double OffsetEndXDip,
    double OffsetEndYDip,
    double ThumbInsetDip = 4.0);

public sealed record VisualTrackSpec(
    string StartAnchorTemplateId,
    string? EndAnchorTemplateId,
    double StartOffsetXDip,
    double StartOffsetYDip,
    double EndOffsetXDip,
    double EndOffsetYDip,
    double MinNccScore = 0.78);

public sealed record EdgeDockedFallback(
    AnchorEdge Edge,
    double StartDxDip,
    double StartDyDip,
    double EndDxDip,
    double EndDyDip);

public sealed record WakeHint(
    AnchorEdge Edge,
    double PointDxDip,
    double PointDyDip,
    int MaxWaitMs = 250);

public sealed record SliderTargetSpec(
    string Id,
    string Name,
    string ProcessName,
    string? WindowClass,
    SliderOrientation Orientation,
    SliderBackendHint PreferredBackend,
    UiaSliderLocator? Uia,
    VisualTrackSpec? VisualTrack,
    EdgeDockedFallback EdgeFallback,
    WakeHint? HoverWake,
    bool UiaWriteVerified = false,
    bool UiaWriteBroken = false,
    DateTime CreatedAtUtc = default,
    DateTime UpdatedAtUtc = default);

public sealed record SliderExecutionResult(
    bool Success,
    string Message,
    double? AppliedPercent,
    bool UsedPhysicalInput,
    bool UiaWriteMarkedBroken = false);
