#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

namespace CustomTouchpad;

public partial class JsonVeriModeli
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool tepside_baslat { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ses_yayin_mikrofon { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? pano_overlay_konum { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? pano_temizleme_modu { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? pano_temizleme_dk { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? pano_tumunu_sil_onay { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool pano_otomatik_yakala { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool pano_gecmis_log { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool pano_gecmis_gorsel_kaydet { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool gizli_one_getir { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool hata_sonrasi_arkaya_at { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int hata_sonrasi_arkaya_bekle_ms { get; set; } = 1000;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? son_calisma_modu { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? sol_kenar_ozel_mod { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? alt_kenar_ozel_mod { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? sag_kenar_modu { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? ust_kenar_modu { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Dictionary<string, string>? kenar_cubuklari { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Dictionary<string, string>? kenar_ses_hedefleri { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Dictionary<string, string>? kenar_mikrofon_hedefleri { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool alt_kenar_degisken_bar { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool iki_parmak_yakinlastirma_engelle { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool iki_parmak_kaydirma_engelle { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool iki_parmak_tik_engelle { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int[]? kapali_bolgeler { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? ebru_ses_duzeyi { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? ebru_ses_karakteri { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? uc_parmak_modu { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? dil { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? yuzey_modu { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool yuzey_kurulum_tamam { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool baslangic_varsayilanlari_uygulandi { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool giris_rehberi_kapatildi { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool hibrit_duyuru_kapatildi { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? hibrit_el { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool? hibrit_alt_tik { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool? hibrit_birincil_ses { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool hibrit_ikincil_kenar { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? hibrit_cizim_tetigi { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool? fiziksel_tik_engelleme { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Dictionary<string, string>? hibrit_bolge_modlari { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? jest_bekleme_ms { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? jest_tanima_sikiligi { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public HybridFrameLayout? hibrit_cerceve_duzeni { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? tap_bekleme_ms { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? basili_tutma_ms { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double? kenar_surgu_hassasiyet { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? pad_genislik_mm { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? pad_yukseklik_mm { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? halka_menu_tetik { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool halka_menu_geri_ileri_koru { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string?[]? halka_menu_slotlar { get; set; }
}

internal static class ClickBlockPolicy
{
    // Legacy ayarlar.json files with null fiziksel_tik_engelleme inherit tik_engelleme.
    public static bool ResolvePhysicalClickBlock(JsonVeriModeli? model)
        => model != null && (model.fiziksel_tik_engelleme ?? model.tik_engelleme);
}

internal static class ClipboardPolicy
{
    public const string PosBottomRight = "bottom-right";
    public const string PosBottomLeft = "bottom-left";
    public const string PosTopLeft = "top-left";
    public const string PosTopRight = "top-right";
    public const string PosLeftStrip = "left-strip";

    public const string ClearNever = "never";
    public const string ClearOnModeClose = "on_mode_close";
    public const string ClearTtl = "ttl";

    public const string ConfirmAsk = "confirm";
    public const string ConfirmDirect = "direct";

    public const int DefaultClearMinutes = 30;
    public const int MinClearMinutes = 1;
    public const int MaxClearMinutes = 1440;

    public static string NormalizeOverlayPosition(string? raw)
        => (raw?.Trim().ToLowerInvariant()) switch
        {
            PosBottomLeft => PosBottomLeft,
            PosTopLeft => PosTopLeft,
            PosTopRight => PosTopRight,
            PosLeftStrip => PosLeftStrip,
            _ => PosBottomRight
        };

    public static string NormalizeClearMode(string? raw)
        => (raw?.Trim().ToLowerInvariant()) switch
        {
            ClearOnModeClose => ClearOnModeClose,
            ClearTtl => ClearTtl,
            _ => ClearNever
        };

    public static int NormalizeClearMinutes(int? raw)
        => Math.Clamp(raw ?? DefaultClearMinutes, MinClearMinutes, MaxClearMinutes);

    public static string NormalizeClearAllConfirm(string? raw)
        => (raw?.Trim().ToLowerInvariant()) switch
        {
            ConfirmDirect => ConfirmDirect,
            _ => ConfirmAsk
        };

    public static System.Drawing.Rectangle AdjustWorkingAreaForTaskbar(
        System.Drawing.Rectangle screenBounds,
        System.Drawing.Rectangle workingArea,
        int dpi = 96)
    {
        if (workingArea.Bottom >= screenBounds.Bottom - 2)
        {
            int reserve = (int)Math.Ceiling(56.0 * Math.Max(1.0, (dpi > 0 ? dpi : 96) / 96.0));
            return new System.Drawing.Rectangle(
                workingArea.Left,
                workingArea.Top,
                workingArea.Width,
                Math.Max(120, workingArea.Height - reserve));
        }
        return workingArea;
    }

    public static (System.Drawing.Point Location, System.Drawing.Size Size) CalculateOverlayBounds(
        System.Drawing.Rectangle workingArea,
        string? position,
        int defaultWidth = 364,
        int defaultHeight = 196,
        int stripWidth = 184)
    {
        string pos = NormalizeOverlayPosition(position);
        System.Drawing.Point loc;
        System.Drawing.Size sz;
        switch (pos)
        {
            case PosBottomLeft:
                sz = new System.Drawing.Size(defaultWidth, defaultHeight);
                loc = new System.Drawing.Point(workingArea.Left + 16, workingArea.Bottom - sz.Height - 16);
                break;
            case PosTopLeft:
                sz = new System.Drawing.Size(defaultWidth, defaultHeight);
                loc = new System.Drawing.Point(workingArea.Left + 16, workingArea.Top + 16);
                break;
            case PosTopRight:
                sz = new System.Drawing.Size(defaultWidth, defaultHeight);
                loc = new System.Drawing.Point(workingArea.Right - sz.Width - 16, workingArea.Top + 16);
                break;
            case PosLeftStrip:
                int h = Math.Clamp(workingArea.Height - 40, 320, 480);
                int y = workingArea.Top + Math.Max(8, (workingArea.Height - h) / 2);
                sz = new System.Drawing.Size(stripWidth, h);
                loc = new System.Drawing.Point(workingArea.Left + 12, y);
                break;
            default:
                sz = new System.Drawing.Size(defaultWidth, defaultHeight);
                loc = new System.Drawing.Point(workingArea.Right - sz.Width - 16, workingArea.Bottom - sz.Height - 16);
                break;
        }
        int maxX = Math.Max(workingArea.Left, workingArea.Right - sz.Width);
        int maxY = Math.Max(workingArea.Top, workingArea.Bottom - sz.Height);
        loc = new System.Drawing.Point(
            Math.Clamp(loc.X, workingArea.Left, maxX),
            Math.Clamp(loc.Y, workingArea.Top, maxY));
        return (loc, sz);
    }

    // Bottom-center toast position avoids overlapping the bottom-right Ebru overlay (420x252).
    public static System.Drawing.Point CalculateToastLocation(System.Drawing.Rectangle workingArea, System.Drawing.Size toastSize)
    {
        int x = workingArea.Left + Math.Max(12, (workingArea.Width - toastSize.Width) / 2);
        int y = workingArea.Bottom - toastSize.Height - 22;
        return new System.Drawing.Point(x, y);
    }
}

internal static class EbruSoundPolicy
{
    public const int DefaultPercent = 35;

    public static int ResolvePercent(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return DefaultPercent;
        string trimmed = raw.Trim();
        if (trimmed == "Kapali") return 0;
        if (trimmed == "Fisilti") return DefaultPercent;
        if (trimmed == "Normal") return 70;
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct))
            return Math.Clamp(pct, 0, 100);
        return DefaultPercent;
    }

    public static bool IsValid(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string trimmed = raw.Trim();
        if (trimmed is "Kapali" or "Fisilti" or "Normal") return true;
        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct)
            && pct >= 0 && pct <= 100;
    }

    public static string Resolve(string? raw)
    {
        int pct = ResolvePercent(raw);
        return pct <= 0 ? "Kapali" : pct.ToString(CultureInfo.InvariantCulture);
    }

    public static string? NormalizeForStorage(string? raw)
    {
        int pct = ResolvePercent(raw);
        if (pct <= 0) return "Kapali";
        return pct == DefaultPercent ? null : pct.ToString(CultureInfo.InvariantCulture);
    }

    public static float GainOf(string? raw)
    {
        int pct = ResolvePercent(raw);
        if (pct <= 0) return 0f;
        float p = pct / 100f;
        return MathF.Pow(p, 1.7f) * 0.72f;
    }
}

internal static class EbruSoundCharacterPolicy
{
    public static bool IsValid(string? raw)
        => raw is "Ebru" or "Basit";

    public static string Resolve(string? raw)
        => IsValid(raw) ? raw! : "Ebru";

    public static string? NormalizeForStorage(string? raw)
        => Resolve(raw) == "Ebru" ? null : "Basit";
}

internal static class DisabledRegionPolicy
{
    public static int[] Normalize(IEnumerable<int>? raw)
        => raw == null
            ? Array.Empty<int>()
            : raw.Where(r => r >= 1 && r <= 6).Distinct().OrderBy(r => r).ToArray();

    public static int[]? NormalizeForStorage(IEnumerable<int>? raw)
    {
        var normalized = Normalize(raw);
        return normalized.Length == 0 ? null : normalized;
    }

    public static bool IsDisabled(IEnumerable<int>? raw, int region)
        => region >= 1 && region <= 6 && raw != null && raw.Contains(region);
}

internal static class GestureStrictnessPolicy
{
    public const int DefaultPercent = 80;
    public const int MinPercent = 75;
    public const int MaxPercent = 90;

    public static int ResolvePercent(int? raw)
        => raw.HasValue ? Math.Clamp(raw.Value, MinPercent, MaxPercent) : DefaultPercent;

    public static int? NormalizeForStorage(int percent)
    {
        int clamped = Math.Clamp(percent, MinPercent, MaxPercent);
        return clamped == DefaultPercent ? null : clamped;
    }
}

internal static class EdgeModePolicy
{
    public const string Disabled = "Disabled";

    public static bool IsLegacyValid(string? raw)
        => raw is "Volume" or "Brightness" or "CustomMacro";

    public static bool IsValid(string? raw)
        => raw is "Volume" or "Brightness" or "CustomMacro" or "AppSlider" or "AppAudio" or "MicVolume" or Disabled;

    public static bool IsValidHorizontal(string? raw)
        => IsValid(raw) || raw == "DynamicBar";

    public static string ResolveLeftEdgeMode(JsonVeriModeli model)
        => IsValid(model.sol_kenar_ozel_mod) ? model.sol_kenar_ozel_mod! : model.sol_kenar_modu;

    public static string ResolveRightEdgeMode(string? raw)
        => IsValid(raw) ? raw! : "CustomMacro";

    public static string ResolveTopEdgeMode(string? raw)
        => IsValidHorizontal(raw) ? raw! : "CustomMacro";

    public static string ResolveBottomEdgeMode(JsonVeriModeli model)
        => model.alt_kenar_degisken_bar ? "DynamicBar"
            : IsValid(model.alt_kenar_ozel_mod) ? model.alt_kenar_ozel_mod!
            : model.alt_kenar_modu;

    public static void ApplyLeftEdgeMode(JsonVeriModeli model, string mode)
    {
        if (IsLegacyValid(mode))
        {
            model.sol_kenar_modu = mode;
            model.sol_kenar_ozel_mod = null;
        }
        else if (IsValid(mode))
        {
            // Keep kopru.cs legacy ValidMode happy while persisting extended edge mode.
            model.sol_kenar_modu = "CustomMacro";
            model.sol_kenar_ozel_mod = mode;
        }
    }

    public static void ApplyBottomEdgeMode(JsonVeriModeli model, string mode)
    {
        if (mode == "DynamicBar")
        {
            model.alt_kenar_degisken_bar = true;
            model.alt_kenar_ozel_mod = null;
        }
        else if (IsLegacyValid(mode))
        {
            model.alt_kenar_degisken_bar = false;
            model.alt_kenar_modu = mode;
            model.alt_kenar_ozel_mod = null;
        }
        else if (IsValid(mode))
        {
            model.alt_kenar_degisken_bar = false;
            model.alt_kenar_modu = "CustomMacro";
            model.alt_kenar_ozel_mod = mode;
        }
    }
}

internal static class ThreeFingerModePolicy
{
    public static bool IsValid(string? raw)
        => raw is "Discrete" or "ThreeFingerDrag";

    public static string Resolve(string? raw)
        => IsValid(raw) ? raw! : "Discrete";

    public static bool IsDrag(string? raw)
        => string.Equals(raw, "ThreeFingerDrag", StringComparison.Ordinal);
}

internal static class StartupModePolicy
{
    public static CalismaModu ResolveInitialMode(string? baslangicModu, string? sonMod, out bool armOnFirstTouch)
    {
        switch (baslangicModu)
        {
            case "Duraklatildi":
                armOnFirstTouch = false;
                return CalismaModu.Duraklatildi;
            case "IlkDokunustaEtkin":
                armOnFirstTouch = true;
                return CalismaModu.Tani;
            case "SonMod":
                if (sonMod == "Duraklatildi")
                {
                    armOnFirstTouch = false;
                    return CalismaModu.Duraklatildi;
                }
                if (sonMod == "Etkin")
                {
                    armOnFirstTouch = true;
                    return CalismaModu.Tani;
                }
                armOnFirstTouch = false;
                return CalismaModu.Tani;
            default:
                armOnFirstTouch = false;
                return CalismaModu.Tani;
        }
    }

    public static bool ShouldShowControlCenterOnStart(bool tepsideBaslat, bool testHookEnabled, string[] args)
        => !tepsideBaslat || testHookEnabled || args.Contains("--show-settings");
}

internal static class GestureCooldownPolicy
{
    public const int DefaultMs = 500;
    public const int MinMs = 200;
    public const int MaxMs = 1500;

    public static int ResolveMs(int? raw)
        => raw.HasValue ? Math.Clamp(raw.Value, MinMs, MaxMs) : DefaultMs;

    public static int? NormalizeForStorage(int? raw)
    {
        int value = ResolveMs(raw);
        return value == DefaultMs ? null : value;
    }
}

public sealed class HybridFrameLayout
{
    public double TopHeightPct { get; set; } = HybridFrameLayoutPolicy.DefaultTopHeightPct;
    public double LeftWidthPct { get; set; } = HybridFrameLayoutPolicy.DefaultLeftWidthPct;
    public double RightWidthPct { get; set; } = HybridFrameLayoutPolicy.DefaultRightWidthPct;
    public double K1WidthPct { get; set; } = HybridFrameLayoutPolicy.DefaultCornerWidthPct;
    public double K2WidthPct { get; set; } = HybridFrameLayoutPolicy.DefaultCornerWidthPct;
    public double K1HeightPct { get; set; } = HybridFrameLayoutPolicy.DefaultCornerHeightPct;
    public double K2HeightPct { get; set; } = HybridFrameLayoutPolicy.DefaultCornerHeightPct;
    public double LeftBottomGapPct { get; set; } = HybridFrameLayoutPolicy.DefaultBottomGapPct;
    public double RightBottomGapPct { get; set; } = HybridFrameLayoutPolicy.DefaultBottomGapPct;
}

internal static class HybridFrameLayoutPolicy
{
    public const double DefaultTopHeightPct = 18.0;
    public const double DefaultLeftWidthPct = 14.0;
    public const double DefaultRightWidthPct = 14.0;
    public const double DefaultCornerWidthPct = 22.0;
    public const double DefaultCornerHeightPct = 28.0;
    public const double DefaultBottomGapPct = 25.0;
    public const double MinCenterWidthPct = 64.0;

    private static double ClampFinite(double v, double min, double max, double fallback)
        => double.IsFinite(v) ? Math.Round(Math.Clamp(v, min, max), 1) : fallback;

    public static HybridFrameLayout Default() => new();

    public static HybridFrameLayout Normalize(HybridFrameLayout? raw)
    {
        var src = raw ?? new HybridFrameLayout();
        double top = ClampFinite(src.TopHeightPct, 7.0, 25.0, DefaultTopHeightPct);
        double left = ClampFinite(src.LeftWidthPct, 7.0, 22.0, DefaultLeftWidthPct);
        double right = ClampFinite(src.RightWidthPct, 7.0, 22.0, DefaultRightWidthPct);
        double maxSideTotal = 100.0 - MinCenterWidthPct;
        if (left + right > maxSideTotal)
        {
            double scale = maxSideTotal / (left + right);
            left = Math.Round(Math.Max(7.0, left * scale), 1);
            right = Math.Round(Math.Max(7.0, maxSideTotal - left), 1);
        }
        double k1w = ClampFinite(src.K1WidthPct, Math.Max(7.0, left), 28.0, DefaultCornerWidthPct);
        double k2w = ClampFinite(src.K2WidthPct, Math.Max(7.0, right), 28.0, DefaultCornerWidthPct);
        if (k1w + k2w > 64.0)
        {
            double scale = 64.0 / (k1w + k2w);
            k1w = Math.Round(Math.Max(7.0, k1w * scale), 1);
            k2w = Math.Round(Math.Max(7.0, 64.0 - k1w), 1);
        }
        double gapL = ClampFinite(src.LeftBottomGapPct, 0.0, 65.0, DefaultBottomGapPct);
        double gapR = ClampFinite(src.RightBottomGapPct, 0.0, 65.0, DefaultBottomGapPct);
        double k1hMax = Math.Min(34.0, Math.Max(top, 100.0 - gapL - 6.0));
        double k2hMax = Math.Min(34.0, Math.Max(top, 100.0 - gapR - 6.0));
        double k1h = ClampFinite(src.K1HeightPct, top, k1hMax, Math.Max(top, DefaultCornerHeightPct));
        double k2h = ClampFinite(src.K2HeightPct, top, k2hMax, Math.Max(top, DefaultCornerHeightPct));
        return new HybridFrameLayout
        {
            TopHeightPct = top,
            LeftWidthPct = left,
            RightWidthPct = right,
            K1WidthPct = k1w,
            K2WidthPct = k2w,
            K1HeightPct = k1h,
            K2HeightPct = k2h,
            LeftBottomGapPct = gapL,
            RightBottomGapPct = gapR
        };
    }

    public static bool IsDefault(HybridFrameLayout l) =>
        Math.Abs(l.TopHeightPct - DefaultTopHeightPct) < 0.05
        && Math.Abs(l.LeftWidthPct - DefaultLeftWidthPct) < 0.05
        && Math.Abs(l.RightWidthPct - DefaultRightWidthPct) < 0.05
        && Math.Abs(l.K1WidthPct - DefaultCornerWidthPct) < 0.05
        && Math.Abs(l.K2WidthPct - DefaultCornerWidthPct) < 0.05
        && Math.Abs(l.K1HeightPct - DefaultCornerHeightPct) < 0.05
        && Math.Abs(l.K2HeightPct - DefaultCornerHeightPct) < 0.05
        && Math.Abs(l.LeftBottomGapPct - DefaultBottomGapPct) < 0.05
        && Math.Abs(l.RightBottomGapPct - DefaultBottomGapPct) < 0.05;

    public static HybridFrameLayout? NormalizeForStorage(HybridFrameLayout? raw)
    {
        if (raw == null) return null;
        var norm = Normalize(raw);
        return IsDefault(norm) ? null : norm;
    }
}

internal static class TouchTunablesPolicy
{
    public const int DefaultTapTimeoutMs = 500;
    public const int MinTapTimeoutMs = 200;
    public const int MaxTapTimeoutMs = 700;

    public const int DefaultHoldMs = 600;
    public const int MinHoldMs = 250;
    public const int MaxHoldMs = 1200;

    public const double DefaultEdgeSensitivity = 1.0;
    public const double MinEdgeSensitivity = 0.5;
    public const double MaxEdgeSensitivity = 2.5;

    public const int DefaultPadWidthMm = 115;
    public const int MinPadWidthMm = 70;
    public const int MaxPadWidthMm = 170;

    public const int DefaultPadHeightMm = 72;
    public const int MinPadHeightMm = 45;
    public const int MaxPadHeightMm = 120;

    public static int ResolveTapTimeoutMs(int? raw)
        => raw.HasValue ? Math.Clamp(raw.Value, MinTapTimeoutMs, MaxTapTimeoutMs) : DefaultTapTimeoutMs;

    public static int? NormalizeTapTimeoutMs(int? raw)
    {
        int v = ResolveTapTimeoutMs(raw);
        return v == DefaultTapTimeoutMs ? null : v;
    }

    public static int ResolveHoldMs(int? raw)
        => raw.HasValue ? Math.Clamp(raw.Value, MinHoldMs, MaxHoldMs) : DefaultHoldMs;

    public static int? NormalizeHoldMs(int? raw)
    {
        int v = ResolveHoldMs(raw);
        return v == DefaultHoldMs ? null : v;
    }

    public static double ResolveEdgeSensitivity(double? raw)
        => raw.HasValue && double.IsFinite(raw.Value)
            ? Math.Round(Math.Clamp(raw.Value, MinEdgeSensitivity, MaxEdgeSensitivity), 1)
            : DefaultEdgeSensitivity;

    public static double? NormalizeEdgeSensitivity(double? raw)
    {
        double v = ResolveEdgeSensitivity(raw);
        return Math.Abs(v - DefaultEdgeSensitivity) < 0.05 ? null : v;
    }

    public static int ResolvePadWidthMm(int? raw)
        => raw.HasValue ? Math.Clamp(raw.Value, MinPadWidthMm, MaxPadWidthMm) : DefaultPadWidthMm;

    public static int? NormalizePadWidthMm(int? raw)
    {
        int v = ResolvePadWidthMm(raw);
        return v == DefaultPadWidthMm ? null : v;
    }

    public static int ResolvePadHeightMm(int? raw)
        => raw.HasValue ? Math.Clamp(raw.Value, MinPadHeightMm, MaxPadHeightMm) : DefaultPadHeightMm;

    public static int? NormalizePadHeightMm(int? raw)
    {
        int v = ResolvePadHeightMm(raw);
        return v == DefaultPadHeightMm ? null : v;
    }
}

internal static class RadialMenuTriggerPolicy
{
    public const string Off = "Kapali";
    public const string XButton1 = "XButton1";
    public const string XButton2 = "XButton2";
    public const string Oem3 = "Oem3";
    public const string AltOem3 = "Alt+Oem3";
    public const string CapsLock = "CapsLock";

    public const int VkOem3 = 0xC0;
    public const int VkCapsLock = 0x14;

    public static string ResolveTrigger(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Off;
        string t = raw.Trim();
        if (string.Equals(t, Off, StringComparison.OrdinalIgnoreCase)) return Off;
        if (string.Equals(t, XButton1, StringComparison.OrdinalIgnoreCase)) return XButton1;
        if (string.Equals(t, XButton2, StringComparison.OrdinalIgnoreCase)) return XButton2;
        if (string.Equals(t, Oem3, StringComparison.OrdinalIgnoreCase)) return Oem3;
        if (string.Equals(t, AltOem3, StringComparison.OrdinalIgnoreCase)) return AltOem3;
        if (string.Equals(t, CapsLock, StringComparison.OrdinalIgnoreCase)) return CapsLock;
        if (TryParseCustomShortcut(t, out _, out _, out _, out _, out string canonical))
            return canonical;
        return Off;
    }

    public static bool TryParseCustomShortcut(
        string? raw,
        out int vk,
        out bool requireCtrl,
        out bool requireAlt,
        out bool requireShift,
        out string canonical)
    {
        vk = 0; requireCtrl = false; requireAlt = false; requireShift = false; canonical = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        string? keyCanonical = null;
        bool standaloneAllowed = false;
        foreach (string part in parts)
        {
            string u = part.ToUpperInvariant();
            if (u is "CTRL" or "CONTROL") { requireCtrl = true; continue; }
            if (u == "ALT") { requireAlt = true; continue; }
            if (u == "SHIFT") { requireShift = true; continue; }
            if (keyCanonical != null) return false; // Multiple main keys are invalid.

            if (u.Length == 1 && u[0] >= 'A' && u[0] <= 'Z')
            {
                vk = u[0]; keyCanonical = u; standaloneAllowed = false;
            }
            else if (u.Length == 1 && u[0] >= '0' && u[0] <= '9')
            {
                vk = u[0]; keyCanonical = u; standaloneAllowed = false;
            }
            else if (u.StartsWith('F') && int.TryParse(u[1..], out int fn) && fn is >= 1 and <= 12)
            {
                vk = 0x70 + (fn - 1); keyCanonical = "F" + fn; standaloneAllowed = true;
            }
            else if (u is "SPACE" or "BOŞLUK" or "BOSLUK")
            {
                vk = 0x20; keyCanonical = "Space"; standaloneAllowed = false;
            }
            else if (u == "TAB")
            {
                vk = 0x09; keyCanonical = "Tab"; standaloneAllowed = false;
            }
            else if (u is "INSERT" or "INS")
            {
                vk = 0x2D; keyCanonical = "Insert"; standaloneAllowed = true;
            }
            else if (u is "DELETE" or "DEL")
            {
                vk = 0x2E; keyCanonical = "Delete"; standaloneAllowed = false;
            }
            else if (u == "HOME")
            {
                vk = 0x24; keyCanonical = "Home"; standaloneAllowed = false;
            }
            else if (u == "END")
            {
                vk = 0x23; keyCanonical = "End"; standaloneAllowed = false;
            }
            else if (u is "PAGEUP" or "PGUP")
            {
                vk = 0x21; keyCanonical = "PageUp"; standaloneAllowed = false;
            }
            else if (u is "PAGEDOWN" or "PGDN")
            {
                vk = 0x22; keyCanonical = "PageDown"; standaloneAllowed = false;
            }
            else if (u is "OEM3" or "\"" or "`" or "~")
            {
                vk = VkOem3; keyCanonical = Oem3; standaloneAllowed = true;
            }
            else if (u == "CAPSLOCK")
            {
                vk = VkCapsLock; keyCanonical = CapsLock; standaloneAllowed = true;
            }
            else if ((u.StartsWith("NUMPAD") && u.Length == 7 && u[6] >= '0' && u[6] <= '9')
                || (u.StartsWith("NUM") && u.Length == 4 && u[3] >= '0' && u[3] <= '9'))
            {
                int digit = u[^1] - '0';
                vk = 0x60 + digit; keyCanonical = "NumPad" + digit; standaloneAllowed = true;
            }
            else if (u is "NUMPADADD" or "ADD")
            {
                vk = 0x6B; keyCanonical = "NumPadAdd"; standaloneAllowed = true;
            }
            else if (u is "NUMPADSUBTRACT" or "NUMPADSUB" or "SUBTRACT")
            {
                vk = 0x6D; keyCanonical = "NumPadSub"; standaloneAllowed = true;
            }
            else if (u is "NUMPADMULTIPLY" or "NUMPADMUL" or "MULTIPLY")
            {
                vk = 0x6A; keyCanonical = "NumPadMul"; standaloneAllowed = true;
            }
            else if (u is "NUMPADDIVIDE" or "NUMPADDIV" or "DIVIDE")
            {
                vk = 0x6F; keyCanonical = "NumPadDiv"; standaloneAllowed = true;
            }
            else if (u is "NUMPADDECIMAL" or "NUMPADDEC" or "DECIMAL")
            {
                vk = 0x6E; keyCanonical = "NumPadDec"; standaloneAllowed = true;
            }
            else if (u is "UP" or "ARROWUP")
            {
                vk = 0x26; keyCanonical = "Up"; standaloneAllowed = true;
            }
            else if (u is "DOWN" or "ARROWDOWN")
            {
                vk = 0x28; keyCanonical = "Down"; standaloneAllowed = true;
            }
            else if (u is "LEFT" or "ARROWLEFT")
            {
                vk = 0x25; keyCanonical = "Left"; standaloneAllowed = true;
            }
            else if (u is "RIGHT" or "ARROWRIGHT")
            {
                vk = 0x27; keyCanonical = "Right"; standaloneAllowed = true;
            }
            else
            {
                return false;
            }
        }

        if (vk == 0 || keyCanonical == null) return false;
        if (!standaloneAllowed && !requireCtrl && !requireAlt && !requireShift)
            return false;

        var list = new List<string>(4);
        if (requireCtrl) list.Add("Ctrl");
        if (requireAlt) list.Add("Alt");
        if (requireShift) list.Add("Shift");
        list.Add(keyCanonical);
        canonical = string.Join("+", list);
        return true;
    }

    public static string? NormalizeForStorage(string? raw)
    {
        string resolved = ResolveTrigger(raw);
        return resolved == Off ? null : resolved;
    }

    public static int GetXButtonNumber(string? trigger) => ResolveTrigger(trigger) switch
    {
        XButton1 => 1,
        XButton2 => 2,
        _ => 0
    };

    public static bool TryGetKeyboardTrigger(string? trigger, out int vk, out bool requireAlt)
    {
        bool ok = TryGetKeyboardTrigger(trigger, out vk, out bool reqCtrl, out requireAlt, out bool reqShift);
        return ok && !reqCtrl && !reqShift;
    }

    public static bool TryGetKeyboardTrigger(string? trigger, out int vk, out bool requireCtrl, out bool requireAlt, out bool requireShift)
    {
        vk = 0; requireCtrl = false; requireAlt = false; requireShift = false;
        string resolved = ResolveTrigger(trigger);
        switch (resolved)
        {
            case Oem3:
                vk = VkOem3;
                return true;
            case AltOem3:
                vk = VkOem3;
                requireAlt = true;
                return true;
            case CapsLock:
                vk = VkCapsLock;
                return true;
            default:
                if (resolved is Off or XButton1 or XButton2) return false;
                return TryParseCustomShortcut(resolved, out vk, out requireCtrl, out requireAlt, out requireShift, out _);
        }
    }

    public static string?[]? NormalizePinnedSlots(string?[]? raw)
    {
        if (raw == null) return null;
        var norm = new string?[8];
        bool any = false;
        int len = Math.Min(8, raw.Length);
        for (int i = 0; i < len; i++)
        {
            string? id = string.IsNullOrWhiteSpace(raw[i]) ? null : raw[i]!.Trim();
            norm[i] = id;
            if (id != null) any = true;
        }
        return any ? norm : null;
    }
}

public static class UiLanguagePolicy
{
    public const string En = "en";
    public const string Tr = "tr";

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return En;
        string s = raw.Trim().ToLowerInvariant();
        if (s == Tr || s.StartsWith("tr-", StringComparison.Ordinal)) return Tr;
        return En;
    }

    public static string? NormalizeForStorage(string? raw)
    {
        return Normalize(raw) == Tr ? Tr : null;
    }
}
