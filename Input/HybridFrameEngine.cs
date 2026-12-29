#nullable enable
using System;
using System.Collections.Generic;

namespace CustomTouchpad;

public enum HybridSessionState
{
    Idle = 0,
    MouseAllowed = 1,
    EdgePending = 2,
    EdgeLocked = 3
}

public enum HybridZoneId
{
    Center = 0,
    K1 = 1,
    K2 = 2,
    K3 = 3,
    K4 = 4,
    LeftRail = 5,
    RightRail = 6,
    TopCenter = 7,
    BottomCenter = 8
}

public enum HybridZoneMode
{
    Aktif = 0,
    FareAlani = 1,
    DevreDisi = 2
}

public enum HybridEdgeGesture
{
    None = 0,
    Tap = 1,
    ParallelSlide = 2,
    InwardPull = 3
}

internal static class HybridSurfacePolicy
{
    public const string SurfaceFull = "TamYuzey";
    public const string SurfaceHybrid = "HibritCerceve";
    public const string HandRight = "Sag";
    public const string HandLeft = "Sol";
    public const string DrawCornerPull = "KoseIceCek";
    public const string DrawEdgeDirect = "KenardanDogrudan";
    public const string DrawOff = "Kapali";

    public static readonly string[] ConfigurableZones =
    {
        "K1", "K2", "K3", "K4", "SolKenar", "SagKenar", "UstOrta", "AltOrta"
    };

    public static string ResolveSurfaceMode(string? raw)
        => string.Equals(raw?.Trim(), SurfaceHybrid, StringComparison.OrdinalIgnoreCase)
            ? SurfaceHybrid
            : SurfaceFull;

    public static string? NormalizeSurfaceModeForStorage(string? raw)
        => ResolveSurfaceMode(raw) == SurfaceHybrid ? SurfaceHybrid : null;

    public static bool IsHybrid(JsonVeriModeli? model)
        => model != null && ResolveSurfaceMode(model.yuzey_modu) == SurfaceHybrid;

    public static string ResolveHandedness(string? raw)
        => string.Equals(raw?.Trim(), HandLeft, StringComparison.OrdinalIgnoreCase)
            ? HandLeft
            : HandRight;

    public static string? NormalizeHandednessForStorage(string? raw)
        => ResolveHandedness(raw) == HandLeft ? HandLeft : null;

    public static bool ResolveBottomPhysicalClick(JsonVeriModeli? model)
        => model?.hibrit_alt_tik ?? true;

    public static bool ResolvePrimaryRailVolume(JsonVeriModeli? model)
        => model?.hibrit_birincil_ses ?? true;

    public static bool ResolveSecondaryRailOptIn(JsonVeriModeli? model)
        => model?.hibrit_ikincil_kenar ?? false;

    public static string ResolveDrawTrigger(string? raw)
    {
        string? trimmed = raw?.Trim();
        if (string.Equals(trimmed, DrawOff, StringComparison.OrdinalIgnoreCase))
            return DrawOff;
        if (string.Equals(trimmed, DrawEdgeDirect, StringComparison.OrdinalIgnoreCase))
            return DrawEdgeDirect;
        return DrawCornerPull;
    }

    public static string? NormalizeDrawTriggerForStorage(string? raw)
    {
        string resolved = ResolveDrawTrigger(raw);
        if (resolved == DrawOff) return DrawOff;
        if (resolved == DrawEdgeDirect) return DrawEdgeDirect;
        return null;
    }

    public static string ZoneKey(HybridZoneId zone) => zone switch
    {
        HybridZoneId.K1 => "K1",
        HybridZoneId.K2 => "K2",
        HybridZoneId.K3 => "K3",
        HybridZoneId.K4 => "K4",
        HybridZoneId.LeftRail => "SolKenar",
        HybridZoneId.RightRail => "SagKenar",
        HybridZoneId.TopCenter => "UstOrta",
        HybridZoneId.BottomCenter => "AltOrta",
        _ => "Merkez"
    };

    public static HybridZoneId ParseZoneKey(string? key) => (key?.Trim()) switch
    {
        "K1" => HybridZoneId.K1,
        "K2" => HybridZoneId.K2,
        "K3" => HybridZoneId.K3,
        "K4" => HybridZoneId.K4,
        "SolKenar" => HybridZoneId.LeftRail,
        "SagKenar" => HybridZoneId.RightRail,
        "UstOrta" => HybridZoneId.TopCenter,
        "AltOrta" => HybridZoneId.BottomCenter,
        _ => HybridZoneId.Center
    };

    public static bool TryParseZoneMode(string? raw, out HybridZoneMode mode)
    {
        switch (raw?.Trim())
        {
            case "Aktif":
                mode = HybridZoneMode.Aktif;
                return true;
            case "FareAlani":
                mode = HybridZoneMode.FareAlani;
                return true;
            case "DevreDisi":
                mode = HybridZoneMode.DevreDisi;
                return true;
            default:
                mode = HybridZoneMode.FareAlani;
                return false;
        }
    }

    public static string ZoneModeToString(HybridZoneMode mode) => mode switch
    {
        HybridZoneMode.Aktif => "Aktif",
        HybridZoneMode.DevreDisi => "DevreDisi",
        _ => "FareAlani"
    };

    public static HybridZoneMode ResolveDefaultZoneMode(JsonVeriModeli? model, string zoneKey)
    {
        string hand = ResolveHandedness(model?.hibrit_el);
        bool bottomClick = ResolveBottomPhysicalClick(model);
        bool secondaryOptIn = ResolveSecondaryRailOptIn(model);
        string primaryRail = hand == HandLeft ? "SagKenar" : "SolKenar";
        string secondaryRail = hand == HandLeft ? "SolKenar" : "SagKenar";

        return zoneKey switch
        {
            "UstOrta" => HybridZoneMode.FareAlani,
            "AltOrta" => HybridZoneMode.FareAlani,
            "K1" => HybridZoneMode.Aktif,
            "K2" => HybridZoneMode.Aktif,
            "K3" => bottomClick ? HybridZoneMode.FareAlani : HybridZoneMode.Aktif,
            "K4" => bottomClick ? HybridZoneMode.FareAlani : HybridZoneMode.Aktif,
            _ when zoneKey == primaryRail => HybridZoneMode.Aktif,
            _ when zoneKey == secondaryRail => secondaryOptIn ? HybridZoneMode.Aktif : HybridZoneMode.FareAlani,
            _ => HybridZoneMode.FareAlani
        };
    }

    public static HybridZoneMode ResolveZoneMode(JsonVeriModeli? model, string zoneKey)
    {
        if (model?.hibrit_bolge_modlari != null
            && model.hibrit_bolge_modlari.TryGetValue(zoneKey, out var raw)
            && TryParseZoneMode(raw, out var explicitMode))
        {
            return explicitMode;
        }
        return ResolveDefaultZoneMode(model, zoneKey);
    }

    public static HybridZoneMode ResolveZoneMode(JsonVeriModeli? model, HybridZoneId zone)
    {
        if (zone == HybridZoneId.Center) return HybridZoneMode.FareAlani;
        return ResolveZoneMode(model, ZoneKey(zone));
    }

    public static Dictionary<string, string> ResolveAllZoneModes(JsonVeriModeli? model)
    {
        var result = new Dictionary<string, string>(ConfigurableZones.Length, StringComparer.Ordinal);
        foreach (var key in ConfigurableZones)
            result[key] = ZoneModeToString(ResolveZoneMode(model, key));
        return result;
    }

    public static void ApplyHandednessMirror(JsonVeriModeli model, string newHand)
    {
        string targetHand = ResolveHandedness(newHand);
        string currentHand = ResolveHandedness(model.hibrit_el);
        model.hibrit_el = NormalizeHandednessForStorage(targetHand);
        if (targetHand == currentHand || model.hibrit_bolge_modlari == null || model.hibrit_bolge_modlari.Count == 0)
            return;

        var src = model.hibrit_bolge_modlari;
        var mirrored = new Dictionary<string, string>(src.Count, StringComparer.Ordinal);
        foreach (var pair in src)
        {
            string swapped = pair.Key switch
            {
                "K1" => "K2",
                "K2" => "K1",
                "K3" => "K4",
                "K4" => "K3",
                "SolKenar" => "SagKenar",
                "SagKenar" => "SolKenar",
                _ => pair.Key
            };
            mirrored[swapped] = pair.Value;
        }
        model.hibrit_bolge_modlari = mirrored;
    }

    public static string? ResolveEffectiveEdgeMode(JsonVeriModeli settings, TouchpadEdge edge)
    {
        if (!IsHybrid(settings))
        {
            string mode = edge switch
            {
                TouchpadEdge.Left => EdgeModePolicy.ResolveLeftEdgeMode(settings),
                TouchpadEdge.Right => EdgeModePolicy.ResolveRightEdgeMode(settings.sag_kenar_modu),
                TouchpadEdge.Top => EdgeModePolicy.ResolveTopEdgeMode(settings.ust_kenar_modu),
                _ => EdgeModePolicy.ResolveBottomEdgeMode(settings)
            };
            return string.Equals(mode, EdgeModePolicy.Disabled, StringComparison.Ordinal) ? null : mode;
        }

        HybridZoneId zone = edge switch
        {
            TouchpadEdge.Left => HybridZoneId.LeftRail,
            TouchpadEdge.Right => HybridZoneId.RightRail,
            TouchpadEdge.Top => HybridZoneId.TopCenter,
            _ => HybridZoneId.BottomCenter
        };
        if (ResolveZoneMode(settings, zone) != HybridZoneMode.Aktif)
            return null;

        bool isLeftHand = ResolveHandedness(settings.hibrit_el) == HandLeft;
        TouchpadEdge primaryEdge = isLeftHand ? TouchpadEdge.Right : TouchpadEdge.Left;
        string configured = edge switch
        {
            TouchpadEdge.Left => EdgeModePolicy.ResolveLeftEdgeMode(settings),
            TouchpadEdge.Right => EdgeModePolicy.ResolveRightEdgeMode(settings.sag_kenar_modu),
            TouchpadEdge.Top => EdgeModePolicy.ResolveTopEdgeMode(settings.ust_kenar_modu),
            _ => EdgeModePolicy.ResolveBottomEdgeMode(settings)
        };

        if (string.Equals(configured, EdgeModePolicy.Disabled, StringComparison.Ordinal))
            return null;

        // Respect explicit user choice (e.g. Brightness/Volume/CustomMacro) on the primary rail.
        // Only fall back to Volume when Left-hand uses default unset sag_kenar_modu and primary volume is enabled.
        if (edge == primaryEdge && isLeftHand && string.IsNullOrWhiteSpace(settings.sag_kenar_modu))
            return ResolvePrimaryRailVolume(settings) ? "Volume" : "CustomMacro";

        return configured;
    }

    public static bool HasExistingUserProfile(JsonVeriModeli? model, int macroCount, int bindingCount, int gestureCount)
    {
        if (macroCount > 0 || bindingCount > 0 || gestureCount > 0) return true;
        if (model == null) return false;
        if (model.kapali_bolgeler != null && model.kapali_bolgeler.Length > 0) return true;
        if (!string.IsNullOrWhiteSpace(model.sag_kenar_modu) && model.sag_kenar_modu != "CustomMacro") return true;
        if (!string.IsNullOrWhiteSpace(model.ust_kenar_modu) && model.ust_kenar_modu != "CustomMacro") return true;
        if (model.alt_kenar_degisken_bar) return true;
        if (!string.IsNullOrWhiteSpace(model.yuzey_modu) && model.yuzey_modu != SurfaceFull) return true;
        return false;
    }
}

public sealed class HybridFrameEngine
{
    public const float DefaultWidthMm = 115f;
    public const float DefaultHeightMm = 72f;
    public const float SideStripMm = 11f;
    public const float TopBottomStripMm = 9f;
    public const float CornerHorizontalArmMm = 20f;
    public const float CornerVerticalArmMm = 15f;

    public const int EdgePendingMs = 40;
    public const int PostLiftEdgeDrainMs = 260;
    public const int TypingGuardMs = 200;
    public const int ClutchingWindowMs = 210;
    public const float ClutchingMinDragMm = 10f;
    public const int OneShotDrawTimeoutMs = 2500;

    public const float EdgeDeadzoneMm = 4.5f;
    public const float EdgeAmbiguousMaxMm = 7.5f;
    public const float ParallelConeDeg = 28f;
    public const float InwardPullPerpMinMm = 5f;

    private readonly Dictionary<int, PointF2D> _birthPositions = new();
    private readonly Dictionary<int, PointF2D> _lastPositions = new();
    private readonly HashSet<int> _seenIdsThisFrame = new();

    private bool _multiTouchTainted;
    private int? _primaryContactId;
    private HybridZoneId _pendingZone;
    private HybridZoneId _lockedZone;
    private long _pendingStartedAt = long.MinValue;
    private long _lastKeyboardAt = long.MinValue;
    private long _lastMouseDragEndAt = long.MinValue;
    private float _mouseTravelMm;
    private PointF2D _mouseLastPoint;
    private bool _hasMouseLastPoint;
    private bool _edgeWasCommitted;
    private long _edgeDrainUntilMs;
    private long _oneShotDrawArmedUntilMs;
    private bool _oneShotDrawActive;
    private PointF2D _edgeOriginPt;
    private bool _edgeOriginSet;
    private HybridEdgeGesture _activeEdgeGesture;

    public HybridSessionState State { get; private set; } = HybridSessionState.Idle;
    public HybridZoneId ActiveZone => State == HybridSessionState.EdgeLocked ? _lockedZone : _pendingZone;
    public HybridEdgeGesture ActiveEdgeGesture => _activeEdgeGesture;
    public long EdgeDrainUntilMs => _edgeDrainUntilMs;
    public bool PassiveOnly { get; set; }
    public float PadWidthMm { get; set; } = DefaultWidthMm;
    public float PadHeightMm { get; set; } = DefaultHeightMm;
    public HybridFrameLayout? Layout { get; set; }
    public int BirthPositionCount => _birthPositions.Count;
    public bool MultiTouchTainted => _multiTouchTainted;
    public bool OneShotDrawSessionActive => _oneShotDrawActive;

    public static HybridZoneId ClassifyPoint(PointF2D pt, float widthMm = DefaultWidthMm, float heightMm = DefaultHeightMm)
    {
        if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y)) return HybridZoneId.Center;
        float w = widthMm > 10f ? widthMm : DefaultWidthMm;
        float h = heightMm > 10f ? heightMm : DefaultHeightMm;
        float xMm = Math.Clamp(pt.X / TouchContactEngine.Width, 0f, 1f) * w;
        float yMm = Math.Clamp(pt.Y / TouchContactEngine.Height, 0f, 1f) * h;

        bool leftEdge = xMm <= SideStripMm;
        bool rightEdge = xMm >= w - SideStripMm;
        bool topEdge = yMm <= TopBottomStripMm;
        bool bottomEdge = yMm >= h - TopBottomStripMm;

        bool leftCornerArm = xMm <= CornerHorizontalArmMm;
        bool rightCornerArm = xMm >= w - CornerHorizontalArmMm;
        bool topCornerArm = yMm <= CornerVerticalArmMm;
        bool bottomCornerArm = yMm >= h - CornerVerticalArmMm;

        // 4 L-köşe: üst/alt şerit içinde yatay kol VEYA sol/sağ şerit içinde dikey kol
        if ((topEdge && leftCornerArm) || (leftEdge && topCornerArm)) return HybridZoneId.K1;
        if ((topEdge && rightCornerArm) || (rightEdge && topCornerArm)) return HybridZoneId.K2;
        if ((bottomEdge && leftCornerArm) || (leftEdge && bottomCornerArm)) return HybridZoneId.K3;
        if ((bottomEdge && rightCornerArm) || (rightEdge && bottomCornerArm)) return HybridZoneId.K4;

        if (leftEdge) return HybridZoneId.LeftRail;
        if (rightEdge) return HybridZoneId.RightRail;
        if (topEdge) return HybridZoneId.TopCenter;
        if (bottomEdge) return HybridZoneId.BottomCenter;
        return HybridZoneId.Center;
    }

    public static HybridZoneId ClassifyPoint(PointF2D pt, HybridFrameLayout layout)
    {
        if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y)) return HybridZoneId.Center;
        var l = HybridFrameLayoutPolicy.Normalize(layout);
        double xPct = Math.Clamp(pt.X / TouchContactEngine.Width, 0f, 1f) * 100.0;
        double yPct = Math.Clamp(pt.Y / TouchContactEngine.Height, 0f, 1f) * 100.0;

        if ((xPct <= l.K1WidthPct && yPct <= l.TopHeightPct)
            || (xPct <= l.LeftWidthPct && yPct <= l.K1HeightPct))
            return HybridZoneId.K1;
        if ((xPct >= 100.0 - l.K2WidthPct && yPct <= l.TopHeightPct)
            || (xPct >= 100.0 - l.RightWidthPct && yPct <= l.K2HeightPct))
            return HybridZoneId.K2;
        if (yPct <= l.TopHeightPct) return HybridZoneId.TopCenter;
        if (xPct <= l.LeftWidthPct && yPct <= 100.0 - l.LeftBottomGapPct) return HybridZoneId.LeftRail;
        if (xPct >= 100.0 - l.RightWidthPct && yPct <= 100.0 - l.RightBottomGapPct) return HybridZoneId.RightRail;
        return HybridZoneId.Center;
    }

    public const double ThinRailSidePct = 4.5;
    public const double ThinRailTopPct = 5.5;
    public const double ThinRailMaxYPct = 92.0;

    public static bool IsInThinLeftRail(PointF2D pt)
    {
        if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y)) return false;
        double xPct = Math.Clamp(pt.X / TouchContactEngine.Width, 0f, 1f) * 100.0;
        double yPct = Math.Clamp(pt.Y / TouchContactEngine.Height, 0f, 1f) * 100.0;
        return xPct <= ThinRailSidePct && yPct <= ThinRailMaxYPct;
    }

    public static bool IsInThinRightRail(PointF2D pt)
    {
        if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y)) return false;
        double xPct = Math.Clamp(pt.X / TouchContactEngine.Width, 0f, 1f) * 100.0;
        double yPct = Math.Clamp(pt.Y / TouchContactEngine.Height, 0f, 1f) * 100.0;
        return xPct >= 100.0 - ThinRailSidePct && yPct <= ThinRailMaxYPct;
    }

    public static bool IsInThinTopRail(PointF2D pt)
    {
        if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y)) return false;
        double yPct = Math.Clamp(pt.Y / TouchContactEngine.Height, 0f, 1f) * 100.0;
        return yPct <= ThinRailTopPct;
    }

    public static bool IsInThinBottomRail(PointF2D pt)
    {
        if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y)) return false;
        double yPct = Math.Clamp(pt.Y / TouchContactEngine.Height, 0f, 1f) * 100.0;
        return yPct >= 100.0 - ThinRailTopPct;
    }

    public static int CornerNumberOf(PointF2D pt, HybridFrameLayout layout)
        => ClassifyPoint(pt, layout) switch
        {
            HybridZoneId.K1 => 1,
            HybridZoneId.K2 => 2,
            HybridZoneId.K3 => 3,
            HybridZoneId.K4 => 4,
            _ => 0
        };

    public static int CornerNumberOf(PointF2D pt, float widthMm = DefaultWidthMm, float heightMm = DefaultHeightMm)
        => ClassifyPoint(pt, widthMm, heightMm) switch
        {
            HybridZoneId.K1 => 1,
            HybridZoneId.K2 => 2,
            HybridZoneId.K3 => 3,
            HybridZoneId.K4 => 4,
            _ => 0
        };

    public bool TryGetBirthPosition(int contactId, out PointF2D point)
        => _birthPositions.TryGetValue(contactId, out point);

    public void NoteKeyboardActivity(long nowMs) => _lastKeyboardAt = nowMs;

    public bool IsTypingGuarded(long nowMs)
        => _lastKeyboardAt != long.MinValue && nowMs >= _lastKeyboardAt && nowMs - _lastKeyboardAt < TypingGuardMs;

    public bool IsClutchingGuarded(long nowMs)
        => _lastMouseDragEndAt != long.MinValue && nowMs >= _lastMouseDragEndAt && nowMs - _lastMouseDragEndAt < ClutchingWindowMs;

    public void ArmOneShotDraw(long nowMs)
    {
        _oneShotDrawArmedUntilMs = nowMs + OneShotDrawTimeoutMs;
    }

    public bool IsOneShotDrawArmed(long nowMs)
        => _oneShotDrawArmedUntilMs != 0 && nowMs <= _oneShotDrawArmedUntilMs;

    public void CancelOneShotDraw()
    {
        _oneShotDrawArmedUntilMs = 0;
        _oneShotDrawActive = false;
    }

    public void Reset()
    {
        _birthPositions.Clear();
        _lastPositions.Clear();
        _seenIdsThisFrame.Clear();
        _multiTouchTainted = false;
        _primaryContactId = null;
        _pendingZone = HybridZoneId.Center;
        _lockedZone = HybridZoneId.Center;
        _pendingStartedAt = long.MinValue;
        _mouseTravelMm = 0f;
        _hasMouseLastPoint = false;
        _edgeWasCommitted = false;
        _edgeDrainUntilMs = 0;
        _oneShotDrawArmedUntilMs = 0;
        _oneShotDrawActive = false;
        _edgeOriginSet = false;
        _activeEdgeGesture = HybridEdgeGesture.None;
        State = HybridSessionState.Idle;
    }

    public HybridSessionState ObserveFrame(TouchpadReport frame, Func<HybridZoneId, HybridZoneMode> zoneModeOf, long nowMs)
    {
        if (frame == null) return State;

        if (_oneShotDrawArmedUntilMs != 0 && nowMs > _oneShotDrawArmedUntilMs && !_oneShotDrawActive)
            _oneShotDrawArmedUntilMs = 0;

        // Passive onboarding mode: never lock, never block, keep clean Idle.
        if (PassiveOnly)
        {
            _birthPositions.Clear();
            _lastPositions.Clear();
            _multiTouchTainted = false;
            _primaryContactId = null;
            _edgeDrainUntilMs = 0;
            _edgeWasCommitted = false;
            State = HybridSessionState.Idle;
            return State;
        }

        // Update birthPos table and purge dropped/lifted ContactIds immediately (PTP reuses ContactId).
        _seenIdsThisFrame.Clear();
        int touchingCount = 0;
        TouchpadContact? firstTouching = null;
        foreach (var c in frame.Contacts)
        {
            if (c == null) continue;
            if (c.IsTouching)
            {
                touchingCount++;
                _seenIdsThisFrame.Add(c.ContactId);
                if (!_birthPositions.ContainsKey(c.ContactId))
                    _birthPositions[c.ContactId] = c.Point;
                _lastPositions[c.ContactId] = c.Point;
                if (firstTouching == null) firstTouching = c;
            }
            else
            {
                _birthPositions.Remove(c.ContactId);
                _lastPositions.Remove(c.ContactId);
            }
        }

        if (frame.IsCompleteFrame)
        {
            List<int>? stale = null;
            foreach (var id in _birthPositions.Keys)
            {
                if (!_seenIdsThisFrame.Contains(id))
                {
                    stale ??= new List<int>();
                    stale.Add(id);
                }
            }
            if (stale != null)
            {
                foreach (var id in stale)
                {
                    _birthPositions.Remove(id);
                    _lastPositions.Remove(id);
                }
            }
        }

        bool allUp = frame.IsCompleteFrame && touchingCount == 0;
        bool buttonsUp = !frame.HasButtonData || (!frame.LeftButton && !frame.RightButton);

        // Full reset ONLY when ContactCount == 0 && buttons == 0.
        if (allUp && buttonsUp)
        {
            _birthPositions.Clear();
            _lastPositions.Clear();

            if (State == HybridSessionState.MouseAllowed && _mouseTravelMm >= ClutchingMinDragMm)
                _lastMouseDragEndAt = nowMs;

            if (_edgeWasCommitted || State is HybridSessionState.EdgeLocked or HybridSessionState.EdgePending)
                _edgeDrainUntilMs = nowMs + PostLiftEdgeDrainMs;
            else if (State == HybridSessionState.MouseAllowed)
                _edgeDrainUntilMs = 0;

            if (_oneShotDrawActive)
            {
                _oneShotDrawActive = false;
                _oneShotDrawArmedUntilMs = 0;
            }

            _multiTouchTainted = false;
            _primaryContactId = null;
            _pendingZone = HybridZoneId.Center;
            _lockedZone = HybridZoneId.Center;
            _pendingStartedAt = long.MinValue;
            _mouseTravelMm = 0f;
            _hasMouseLastPoint = false;
            _edgeWasCommitted = false;
            _edgeOriginSet = false;
            _activeEdgeGesture = HybridEdgeGesture.None;
            State = HybridSessionState.Idle;
            return State;
        }

        // Physical button press while idle with 0 contacts (n=0 bottom edge click) stays MouseAllowed/Idle.
        if (allUp && !buttonsUp)
        {
            if (State == HybridSessionState.Idle) return State;
            return State;
        }

        // 2+ active touching contacts irreversibly taint the session until all fingers lift.
        if (touchingCount >= 2)
        {
            _multiTouchTainted = true;
            _oneShotDrawArmedUntilMs = 0;
            _oneShotDrawActive = false;
            _edgeWasCommitted = false;
            _edgeOriginSet = false;
            _activeEdgeGesture = HybridEdgeGesture.None;
            State = HybridSessionState.MouseAllowed;
            return State;
        }

        // Once tainted or already in MouseAllowed, NEVER re-evaluate into EdgeLocked on 2->1 drop.
        if (_multiTouchTainted || State == HybridSessionState.MouseAllowed)
        {
            State = HybridSessionState.MouseAllowed;
            if (firstTouching != null)
            {
                if (_hasMouseLastPoint)
                {
                    float dxMm = (firstTouching.Point.X - _mouseLastPoint.X) / TouchContactEngine.Width * PadWidthMm;
                    float dyMm = (firstTouching.Point.Y - _mouseLastPoint.Y) / TouchContactEngine.Height * PadHeightMm;
                    _mouseTravelMm += MathF.Sqrt(dxMm * dxMm + dyMm * dyMm);
                }
                _mouseLastPoint = firstTouching.Point;
                _hasMouseLastPoint = true;
            }
            return State;
        }

        if (firstTouching == null) return State;

        // Track primary contact.
        if (_primaryContactId == null)
        {
            _primaryContactId = firstTouching.ContactId;
            _mouseLastPoint = firstTouching.Point;
            _hasMouseLastPoint = true;
            _mouseTravelMm = 0f;
        }

        // Decision is ALWAYS based on birthPos (survives early Confidence=0 frames).
        PointF2D birthPos = _birthPositions.TryGetValue(firstTouching.ContactId, out var bp) ? bp : firstTouching.Point;
        HybridZoneId zone = Layout != null ? ClassifyPoint(birthPos, Layout) : ClassifyPoint(birthPos, PadWidthMm, PadHeightMm);
        HybridZoneMode zoneMode = zone == HybridZoneId.Center ? HybridZoneMode.FareAlani : zoneModeOf(zone);

        // One-Shot Draw armed: a confident single contact anywhere enters EdgeLocked for drawing.
        if (State == HybridSessionState.Idle && IsOneShotDrawArmed(nowMs) && firstTouching.IsConfident)
        {
            _oneShotDrawActive = true;
            _lockedZone = zone;
            _edgeWasCommitted = true;
            _edgeOriginPt = birthPos;
            _edgeOriginSet = true;
            State = HybridSessionState.EdgeLocked;
            return State;
        }

        if (State == HybridSessionState.Idle)
        {
            if (zone == HybridZoneId.Center || zoneMode != HybridZoneMode.Aktif
                || IsTypingGuarded(nowMs) || IsClutchingGuarded(nowMs))
            {
                State = HybridSessionState.MouseAllowed;
                return State;
            }

            _pendingZone = zone;
            _pendingStartedAt = nowMs;
            _edgeOriginPt = birthPos;
            _edgeOriginSet = true;
            if (firstTouching.IsConfident && EdgePendingMs <= 0)
            {
                _lockedZone = zone;
                _edgeWasCommitted = true;
                State = HybridSessionState.EdgeLocked;
            }
            else
            {
                State = HybridSessionState.EdgePending;
            }
            return State;
        }

        if (State == HybridSessionState.EdgePending)
        {
            if (zone == HybridZoneId.Center || zoneMode != HybridZoneMode.Aktif
                || IsTypingGuarded(nowMs) || IsClutchingGuarded(nowMs))
            {
                State = HybridSessionState.MouseAllowed;
                return State;
            }

            if (firstTouching.IsConfident && nowMs - _pendingStartedAt >= EdgePendingMs)
            {
                _lockedZone = _pendingZone;
                _edgeWasCommitted = true;
                State = HybridSessionState.EdgeLocked;
            }
            return State;
        }

        // State == EdgeLocked: stay locked until lift; classify gesture if not yet committed to ParallelSlide.
        if (_edgeOriginSet && _activeEdgeGesture != HybridEdgeGesture.ParallelSlide && _activeEdgeGesture != HybridEdgeGesture.InwardPull)
        {
            var g = ClassifyEdgeMovement(_lockedZone, _edgeOriginPt, firstTouching.Point, PadWidthMm, PadHeightMm);
            if (g is HybridEdgeGesture.ParallelSlide or HybridEdgeGesture.InwardPull)
                _activeEdgeGesture = g;
        }

        return State;
    }

    public static HybridEdgeGesture ClassifyEdgeMovement(
        HybridZoneId zone,
        PointF2D start,
        PointF2D current,
        float widthMm = DefaultWidthMm,
        float heightMm = DefaultHeightMm)
    {
        float w = widthMm > 10f ? widthMm : DefaultWidthMm;
        float h = heightMm > 10f ? heightMm : DefaultHeightMm;
        float dxMm = (current.X - start.X) / TouchContactEngine.Width * w;
        float dyMm = (current.Y - start.Y) / TouchContactEngine.Height * h;
        float distMm = MathF.Sqrt(dxMm * dxMm + dyMm * dyMm);

        if (distMm < EdgeDeadzoneMm)
            return HybridEdgeGesture.Tap;

        // Corners always favor inward diagonal pull rather than parallel sliding.
        if (zone is HybridZoneId.K1 or HybridZoneId.K2 or HybridZoneId.K3 or HybridZoneId.K4)
        {
            bool dirOk = zone switch
            {
                HybridZoneId.K1 => dxMm > 0f && dyMm > 0f,
                HybridZoneId.K2 => dxMm < 0f && dyMm > 0f,
                HybridZoneId.K3 => dxMm > 0f && dyMm < 0f,
                HybridZoneId.K4 => dxMm < 0f && dyMm < 0f,
                _ => false
            };
            if (!dirOk) return HybridEdgeGesture.None;
            float angleDeg = MathF.Atan2(MathF.Abs(dyMm), MathF.Abs(dxMm)) * (180f / MathF.PI);
            if (angleDeg >= 20f && angleDeg <= 70f)
                return HybridEdgeGesture.InwardPull;
            return HybridEdgeGesture.None;
        }

        // Side rails: parallel axis is Y; inward axis is +X (left) or -X (right).
        if (zone is HybridZoneId.LeftRail or HybridZoneId.RightRail)
        {
            float inward = zone == HybridZoneId.LeftRail ? dxMm : -dxMm;
            float angleFromParallelDeg = MathF.Atan2(MathF.Abs(dxMm), MathF.Abs(dyMm)) * (180f / MathF.PI);

            if (angleFromParallelDeg <= ParallelConeDeg)
                return HybridEdgeGesture.ParallelSlide;

            if (inward > 0f && angleFromParallelDeg >= 45f)
                return HybridEdgeGesture.InwardPull;

            // Ambiguous band (28..45 deg): wait until 7.5 mm.
            if (distMm < EdgeAmbiguousMaxMm)
                return HybridEdgeGesture.None;

            return inward >= InwardPullPerpMinMm
                ? HybridEdgeGesture.InwardPull
                : HybridEdgeGesture.ParallelSlide;
        }

        // Top/bottom center strips (if explicitly enabled): parallel axis is X.
        if (zone is HybridZoneId.TopCenter or HybridZoneId.BottomCenter)
        {
            float inward = zone == HybridZoneId.TopCenter ? dyMm : -dyMm;
            float angleFromParallelDeg = MathF.Atan2(MathF.Abs(dyMm), MathF.Abs(dxMm)) * (180f / MathF.PI);

            if (angleFromParallelDeg <= ParallelConeDeg)
                return HybridEdgeGesture.ParallelSlide;
            if (inward > 0f && angleFromParallelDeg >= 45f)
                return HybridEdgeGesture.InwardPull;
            if (distMm < EdgeAmbiguousMaxMm)
                return HybridEdgeGesture.None;
            return inward >= InwardPullPerpMinMm
                ? HybridEdgeGesture.InwardPull
                : HybridEdgeGesture.ParallelSlide;
        }

        return HybridEdgeGesture.None;
    }
}
