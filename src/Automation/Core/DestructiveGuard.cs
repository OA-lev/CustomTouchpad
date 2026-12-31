using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CustomTouchpad;

internal enum ActionRiskLevel
{
    Safe,
    Guarded,
    Blocked
}

internal readonly record struct DestructiveGuardResult(ActionRiskLevel Level, string Reason);

internal static class DestructiveGuard
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly string[] TurkishDestructiveTerms =
    {
        "sil", "kaldır", "temizle", "sıfırla", "gönder", "yayınla", "paylaş",
        "onayla", "öde", "satın al", "sipariş", "transfer", "havale", "kaydet",
        "üzerine yaz", "çıkış", "oturumu kapat"
    };

    private static readonly string[] EnglishDestructiveTerms =
    {
        "delete", "remove", "purge", "reset", "send", "submit", "publish",
        "post", "confirm", "approve", "pay", "buy", "checkout", "order",
        "save", "overwrite", "sign out", "log out"
    };

    private static readonly Regex TurkishDestructiveRegex = BuildRegex(TurkishDestructiveTerms, Turkish);
    private static readonly Regex EnglishDestructiveRegex = BuildRegex(EnglishDestructiveTerms, CultureInfo.InvariantCulture);

    private static Regex BuildRegex(string[] terms, CultureInfo culture)
    {
        var escaped = new string[terms.Length];
        for (int i = 0; i < terms.Length; i++)
            escaped[i] = Regex.Escape(terms[i].ToLower(culture));
        string pattern = @"(?<![\p{L}\p{N}])(?:" + string.Join("|", escaped) + @")(?![\p{L}\p{N}])";
        return new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
    }

    internal static bool AllowsPhysicalFallback(DestructiveGuardResult result)
        => result.Level == ActionRiskLevel.Safe;

    internal static double ComputeSaturatedRedRatio(byte[]? pngBytes)
    {
        if (pngBytes == null || pngBytes.Length == 0) return 0.0;
        try
        {
            using var ms = new MemoryStream(pngBytes, writable: false);
            using var raw = new Bitmap(ms);
            using var bmp = raw.PixelFormat == PixelFormat.Format32bppArgb
                ? new Bitmap(raw)
                : raw.Clone(new Rectangle(0, 0, raw.Width, raw.Height), PixelFormat.Format32bppArgb);
            int total = bmp.Width * bmp.Height;
            if (total <= 0)
            {
                MacroTrace.Warn("guard", "destructive.red-ratio-error", "Görsel şablon boyutu geçersiz; güvenlik kapısı kapalı tutuluyor.");
                return 1.0;
            }

            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int redCount = 0;
            try
            {
                int rowBytes = data.Width * 4;
                byte[] rowBuf = new byte[rowBytes];
                for (int y = 0; y < data.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), rowBuf, 0, rowBytes);
                    for (int x = 0; x < data.Width; x++)
                    {
                        int idx = x * 4;
                        byte b = rowBuf[idx];
                        byte g = rowBuf[idx + 1];
                        byte r = rowBuf[idx + 2];
                        RgbToHsv(r, g, b, out double h, out double s, out double v);
                        if ((h <= 12.0 || h >= 345.0) && s >= 0.55 && v >= 0.45)
                            redCount++;
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return (double)redCount / total;
        }
        catch (Exception ex)
        {
            MacroTrace.Warn("guard", "destructive.red-ratio-error", "Görsel şablon kırmızı dolgu analizi başarısız oldu; güvenlik kapısı kapalı tutuluyor.", error: ex);
            return 1.0;
        }
    }

    private static void RgbToHsv(byte rByte, byte gByte, byte bByte, out double h, out double s, out double v)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        v = max;
        s = max <= 0.0001 ? 0.0 : delta / max;
        if (delta <= 0.0001)
        {
            h = 0.0;
            return;
        }

        if (max == r)
            h = 60.0 * (((g - b) / delta) % 6.0);
        else if (max == g)
            h = 60.0 * (((b - r) / delta) + 2.0);
        else
            h = 60.0 * (((r - g) / delta) + 4.0);

        if (h < 0.0) h += 360.0;
    }

    private static string? FindDestructiveKeyword(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trMatch = TurkishDestructiveRegex.Match(text.ToLower(Turkish));
        if (trMatch.Success) return trMatch.Value;
        var enMatch = EnglishDestructiveRegex.Match(text.ToLowerInvariant());
        return enMatch.Success ? enMatch.Value : null;
    }

    internal static DestructiveGuardResult Evaluate(
        string? name,
        string? helpText,
        string? ocrText,
        string? dialogTitle,
        string? controlType,
        bool hasExpandCollapse,
        bool isInModalDialog,
        byte[]? templatePngBytes = null)
    {
        // Signal 1: TR/EN destructive keyword stems
        string? hit = FindDestructiveKeyword(name)
            ?? FindDestructiveKeyword(helpText)
            ?? FindDestructiveKeyword(ocrText)
            ?? FindDestructiveKeyword(dialogTitle);
        if (hit != null)
            return new(ActionRiskLevel.Blocked, "keyword:" + hit);

        // Signal 2: saturated red HSV fill ratio in the visual template
        if (ComputeSaturatedRedRatio(templatePngBytes) >= 0.35)
            return new(ActionRiskLevel.Blocked, "red-icon-fill");

        // Signal 3: context and control-type policy
        if (hasExpandCollapse || controlType is "TabItem" or "TreeItem" or "ComboBox" or "CheckBox"
            or "RadioButton" or "Edit" or "MenuItem" or "ListItem" or "SplitButton")
            return new(ActionRiskLevel.Safe, "navigation-or-state");

        if (isInModalDialog && controlType == "Button")
            return new(ActionRiskLevel.Blocked, "modal-dialog-button");

        if (controlType is "Button" or "Hyperlink"
            && (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(ocrText)))
            return new(ActionRiskLevel.Safe, "named-non-destructive-button");

        return new(ActionRiskLevel.Guarded, "unnamed-or-unknown");
    }
}
