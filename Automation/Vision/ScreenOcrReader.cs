#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace CustomTouchpad;

internal readonly record struct OcrReadResult(
    bool Ok,
    string Text,
    string Status,
    int ConsensusCount,
    int Attempts);

/// <summary>
/// Sıfır-NuGet Windows.Media.Ocr bölge okuyucusu:
/// koyu tema ters çevirme, %2–%98 kontrast germe, opsiyonel Otsu ikileştirme,
/// dinamik büyütme, profil bazlı karakter onarımı ve 3 kare uzlaşmalı oylama.
/// </summary>
internal static class ScreenOcrReader
{
    internal const string ProfileClockTime = "Saat / Süre";
    internal const string ProfileGeneral = "Genel";
    internal const string ProfileNumeric = "Sayı";
    internal const string ProfilePercentage = "Yüzde";

    internal static readonly string[] Profiles =
    {
        ProfileClockTime,
        ProfileGeneral,
        ProfileNumeric,
        ProfilePercentage
    };

    internal const string LanguageAuto = "Otomatik";
    internal static readonly string[] Languages =
    {
        LanguageAuto,
        "tr-TR",
        "en-US",
        "ru-RU",
        "ar-SA",
        "de-DE",
        "fr-FR",
        "es-ES",
        "pt-BR",
        "ja-JP",
        "zh-Hans-CN"
    };

    internal static string? NormalizeLanguageTag(string? raw)
    {
        string s = (raw ?? "").Trim();
        if (s.Length == 0
            || string.Equals(s, LanguageAuto, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s, "Auto", StringComparison.OrdinalIgnoreCase))
            return null;
        return s;
    }

    private static readonly Regex ClockSepRegex = new(@"(?<=\d)[;\.](?=\d{2}\b)", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ClockSpaceRegex = new(@"\s*:\s*", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ClockValidRegex = new(@"\b\d{1,2}:\d{2}(:\d{2})?\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PercentValidRegex = new(@"\d{1,3}([.,]\d+)?%", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static Bitmap PreprocessForOcr(CapturedFrame roi, bool binarize)
    {
        ArgumentNullException.ThrowIfNull(roi);
        int w = roi.Width;
        int h = roi.Height;
        int count = w * h;
        byte[] luma = new byte[count];
        int[] hist = new int[256];

        // 1. Rec.709 gri tonlama
        int idx = 0;
        for (int y = 0; y < h; y++)
        {
            var row = roi.GetRowSpan(y);
            for (int x = 0; x < w; x++)
            {
                int o = x * 4;
                int b = row[o];
                int g = row[o + 1];
                int r = row[o + 2];
                byte lum = (byte)((54 * r + 183 * g + 19 * b) >> 8);
                luma[idx++] = lum;
            }
        }

        // 2. Kenar piksellerinin medyan parlaklığı < 128 ise koyu tema → ters çevir
        var borderSamples = new List<byte>((w + h) * 2);
        for (int x = 0; x < w; x++)
        {
            borderSamples.Add(luma[x]);
            if (h > 1) borderSamples.Add(luma[(h - 1) * w + x]);
        }
        for (int y = 1; y < h - 1; y++)
        {
            borderSamples.Add(luma[y * w]);
            if (w > 1) borderSamples.Add(luma[y * w + (w - 1)]);
        }
        borderSamples.Sort();
        byte medianBorder = borderSamples.Count > 0 ? borderSamples[borderSamples.Count / 2] : (byte)255;
        bool invert = medianBorder < 128;

        for (int i = 0; i < count; i++)
        {
            if (invert) luma[i] = (byte)(255 - luma[i]);
            hist[luma[i]]++;
        }

        // 3. %2–%98 yüzdelik kontrast germe
        int lowTarget = Math.Max(0, (int)Math.Floor(count * 0.02));
        int highTarget = Math.Min(count - 1, (int)Math.Ceiling(count * 0.98));
        int acc = 0;
        int pLow = 0, pHigh = 255;
        for (int i = 0; i < 256; i++)
        {
            acc += hist[i];
            if (acc >= lowTarget) { pLow = i; break; }
        }
        acc = 0;
        for (int i = 0; i < 256; i++)
        {
            acc += hist[i];
            if (acc >= highTarget) { pHigh = i; break; }
        }

        int range = pHigh - pLow;
        int[] stretchedHist = new int[256];
        if (range > 4)
        {
            for (int i = 0; i < count; i++)
            {
                int val = (luma[i] - pLow) * 255 / range;
                byte clamped = (byte)Math.Clamp(val, 0, 255);
                luma[i] = clamped;
                stretchedHist[clamped]++;
            }
        }
        else
        {
            Array.Copy(hist, stretchedHist, 256);
        }

        // 4. Opsiyonel Otsu ikileştirme
        if (binarize)
        {
            int thresh = ComputeOtsuThreshold(stretchedHist, count);
            for (int i = 0; i < count; i++)
                luma[i] = luma[i] < thresh ? (byte)0 : (byte)255;
        }

        // Gri tamponu geçici BGRA bitmap'e yaz
        using var grayBmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var gData = grayBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            byte[] rowBuf = new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                int baseIdx = y * w;
                for (int x = 0; x < w; x++)
                {
                    byte v = luma[baseIdx + x];
                    int o = x * 4;
                    rowBuf[o] = v;
                    rowBuf[o + 1] = v;
                    rowBuf[o + 2] = v;
                    rowBuf[o + 3] = 255;
                }
                Marshal.Copy(rowBuf, 0, IntPtr.Add(gData.Scan0, y * gData.Stride), rowBuf.Length);
            }
        }
        finally
        {
            grayBmp.UnlockBits(gData);
        }

        // 5. Dinamik büyütme (hedef yükseklik >= 48 px) + 24 px beyaz kenarlık (min 64x64)
        int scale = Math.Clamp((int)Math.Ceiling(48.0 / Math.Max(1, h)), 2, 4);
        const int pad = 24;
        int scaledW = w * scale;
        int scaledH = h * scale;
        int outW = Math.Max(64, scaledW + pad * 2);
        int outH = Math.Max(64, scaledH + pad * 2);
        int drawX = (outW - scaledW) / 2;
        int drawY = (outH - scaledH) / 2;

        var outBmp = new Bitmap(outW, outH, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(outBmp))
        {
            g.Clear(Color.White);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(grayBmp, drawX, drawY, scaledW, scaledH);
        }
        return outBmp;
    }

    private static int ComputeOtsuThreshold(int[] hist, int total)
    {
        if (total <= 0) return 128;
        double sum = 0;
        for (int t = 0; t < 256; t++) sum += t * hist[t];
        double sumB = 0;
        int wB = 0;
        double maxVar = -1;
        int threshold = 128;
        for (int t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            int wF = total - wB;
            if (wF == 0) break;
            sumB += t * hist[t];
            double mB = sumB / wB;
            double mF = (sum - sumB) / wF;
            double diff = mB - mF;
            double varBetween = (double)wB * wF * diff * diff;
            if (varBetween > maxVar)
            {
                maxVar = varBetween;
                threshold = t;
            }
        }
        return threshold;
    }

    internal static OcrEngine? TryCreateOcrEngine(string? preferredLanguage = null)
    {
        string? normalizedLang = NormalizeLanguageTag(preferredLanguage);
        if (normalizedLang != null)
        {
            try
            {
                var lang = new Language(normalizedLang);
                if (OcrEngine.IsLanguageSupported(lang))
                {
                    var engine = OcrEngine.TryCreateFromLanguage(lang);
                    if (engine != null) return engine;
                }
            }
            catch { }
            MacroTrace.Warn("ocr", "language.missing", $"Requested OCR language pack '{normalizedLang}' is not installed; falling back to default.");
        }

        var profileEngine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (profileEngine != null) return profileEngine;

        var available = OcrEngine.AvailableRecognizerLanguages;
        if (available != null && available.Count > 0)
        {
            var preferred = available.FirstOrDefault(l => l.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                ?? available.FirstOrDefault(l => l.LanguageTag.StartsWith("tr", StringComparison.OrdinalIgnoreCase))
                ?? available[0];
            var fallbackEngine = OcrEngine.TryCreateFromLanguage(preferred);
            if (fallbackEngine != null) return fallbackEngine;
        }

        MacroTrace.Warn("ocr", "engine.unavailable", "No Windows OCR language pack is installed.");
        return null;
    }

    internal static string RecognizeBitmap(Bitmap bmp, CancellationToken token, string? preferredLanguage = null)
    {
        token.ThrowIfCancellationRequested();
        var engine = TryCreateOcrEngine(preferredLanguage);
        if (engine == null) return "";

        var upFrame = CapturedFrame.FromBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height), 1.0f, "OcrPreprocess");
        var buffer = upFrame.BgraPixels.AsBuffer();
        using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
            buffer,
            BitmapPixelFormat.Bgra8,
            bmp.Width,
            bmp.Height,
            BitmapAlphaMode.Premultiplied);

        token.ThrowIfCancellationRequested();
        var ocrResult = engine.RecognizeAsync(softwareBitmap).AsTask(token).GetAwaiter().GetResult();
        if (ocrResult == null || ocrResult.Lines.Count == 0) return "";
        return string.Join(" ", ocrResult.Lines.Select(l => l.Text?.Trim()).Where(s => !string.IsNullOrEmpty(s))).Trim();
    }

    internal static string ReadSingleFrame(CapturedFrame roi, string profile, CancellationToken token, string? preferredLanguage = null)
    {
        using (var softBmp = PreprocessForOcr(roi, binarize: false))
        {
            string raw = RecognizeBitmap(softBmp, token, preferredLanguage);
            var (norm, valid) = ApplyProfile(raw, profile);
            if (valid) return norm;
        }

        using (var binBmp = PreprocessForOcr(roi, binarize: true))
        {
            string raw2 = RecognizeBitmap(binBmp, token, preferredLanguage);
            var (norm2, valid2) = ApplyProfile(raw2, profile);
            return valid2 ? norm2 : raw2.Trim();
        }
    }

    internal static (string Normalized, bool IsValid) ApplyProfile(string raw, string profile)
    {
        string s = (raw ?? "").Trim();
        if (s.Length == 0) return ("", false);

        if (profile is ProfileNumeric or ProfileClockTime or ProfilePercentage)
        {
            s = s.Replace('O', '0').Replace('o', '0').Replace('D', '0').Replace('Q', '0')
                 .Replace('l', '1').Replace('I', '1').Replace('|', '1')
                 .Replace('S', '5').Replace('s', '5')
                 .Replace('B', '8')
                 .Replace('Z', '2');
        }

        if (profile == ProfileClockTime)
        {
            s = ClockSepRegex.Replace(s, ":");
            s = ClockSpaceRegex.Replace(s, ":");
            return (s, ClockValidRegex.IsMatch(s));
        }

        if (profile == ProfilePercentage)
        {
            s = s.Replace(" ", "");
            return (s, PercentValidRegex.IsMatch(s));
        }

        if (profile == ProfileNumeric)
        {
            return (s, s.Any(char.IsAsciiDigit));
        }

        return (s, true);
    }

    internal static async Task<OcrReadResult> ReadWithConsensusAsync(
        Func<CancellationToken, Task<string>> readOnce,
        string profile,
        int frames,
        Func<int, CancellationToken, Task>? delayAsync,
        CancellationToken token)
    {
        int totalFrames = Math.Clamp(frames, 1, 5);
        var wait = delayAsync ?? ((ms, t) => Task.Delay(ms, t));
        var validReads = new List<string>(totalFrames);
        int nonEmptyCount = 0;

        for (int i = 0; i < totalFrames; i++)
        {
            token.ThrowIfCancellationRequested();
            string raw = await readOnce(token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(raw)) nonEmptyCount++;
            var (norm, isValid) = ApplyProfile(raw, profile);
            if (isValid) validReads.Add(norm);
            if (i + 1 < totalFrames)
                await wait(110, token).ConfigureAwait(false);
        }

        if (totalFrames == 1)
        {
            if (validReads.Count == 1)
                return new OcrReadResult(true, validReads[0], "Ok", 1, 1);
            return new OcrReadResult(false, "", nonEmptyCount == 0 ? "Empty" : "Invalid", 0, 1);
        }

        if (validReads.Count == 0)
        {
            if (nonEmptyCount == 0)
                MacroTrace.Info("ocr", "read.empty", "OCR returned empty text.", new { profile, totalFrames });
            return new OcrReadResult(false, "", nonEmptyCount == 0 ? "Empty" : "Unstable", 0, totalFrames);
        }

        var topGroup = validReads
            .GroupBy(x => x, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .First();

        if (topGroup.Count() >= 2)
            return new OcrReadResult(true, topGroup.Key, "Ok", topGroup.Count(), totalFrames);

        if (profile == ProfileClockTime && validReads.Count >= 2)
        {
            var seconds = new List<long>(validReads.Count);
            bool allParsed = true;
            foreach (var r in validReads)
            {
                try
                {
                    string secStr = MacroBlock6A.ParseText(r, MacroBlock6A.ModeDurationFirst, "", "", "");
                    seconds.Add(long.Parse(secStr, System.Globalization.CultureInfo.InvariantCulture));
                }
                catch
                {
                    allParsed = false;
                    break;
                }
            }
            if (allParsed)
            {
                bool monotonic = true;
                for (int i = 1; i < seconds.Count; i++)
                {
                    long diff = seconds[i] - seconds[i - 1];
                    if (diff is < 0 or > 1) { monotonic = false; break; }
                }
                if (monotonic)
                    return new OcrReadResult(true, validReads[^1], "ClockMonotonic", validReads.Count, totalFrames);
            }
        }

        return new OcrReadResult(false, "", "Unstable", topGroup.Count(), totalFrames);
    }

    internal static Rectangle ResolveTemplateRoiLocal(
        CapturedFrame frame,
        ImageTemplate template,
        string anchorMode,
        MatchCandidate? visualMatch,
        int offsetX,
        int offsetY,
        int boxWidth,
        int boxHeight)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(template);
        var full = new Rectangle(0, 0, frame.Width, frame.Height);

        if (string.Equals(anchorMode, MacroBlock6B.AnchorModeVisualOffset, StringComparison.OrdinalIgnoreCase)
            && visualMatch != null)
        {
            Rectangle anchorLocal = visualMatch.ScreenBounds is { Width: > 0, Height: > 0 } sb
                ? new Rectangle(sb.X - frame.Bounds.X, sb.Y - frame.Bounds.Y, sb.Width, sb.Height)
                : visualMatch.LocalBounds;
            double scale = anchorLocal.Height / (double)Math.Max(1, template.Geometry.ButtonHeight);
            int w = boxWidth > 0 ? Math.Max(4, (int)Math.Round(boxWidth * scale)) : Math.Max(40, (int)Math.Round(140 * scale));
            int h = boxHeight > 0 ? Math.Max(4, (int)Math.Round(boxHeight * scale)) : Math.Max(16, anchorLocal.Height + 8);
            int x = anchorLocal.Right + (int)Math.Round(offsetX * scale);
            int y = anchorLocal.Top + (int)Math.Round(offsetY * scale);
            return Rectangle.Intersect(new Rectangle(x, y, w, h), full);
        }

        double dpiRatio = template.Geometry.CaptureDpiScale > 0
            ? frame.DpiScale / template.Geometry.CaptureDpiScale
            : 1.0;
        int bw = Math.Max(4, (int)Math.Round(template.Geometry.ButtonWidth * dpiRatio));
        int bh = Math.Max(4, (int)Math.Round(template.Geometry.ButtonHeight * dpiRatio));
        if (template.SearchScope?.Mode == SearchScopeMode.VirtualDesktop
            && template.Geometry.CaptureWindowWidth > 0
            && template.Geometry.CaptureWindowHeight > 0
            && template.Geometry.WindowRatioRect is { Width: > 0, Height: > 0 } ratio)
        {
            int rx = (int)Math.Round(ratio.X * template.Geometry.CaptureWindowWidth * dpiRatio);
            int ry = (int)Math.Round(ratio.Y * template.Geometry.CaptureWindowHeight * dpiRatio);
            return Rectangle.Intersect(new Rectangle(rx, ry, bw, bh), full);
        }
        var a = template.Geometry.Anchor;
        var scaledAnchor = new TemplateAnchor(
            a.HorizontalEdge,
            (int)Math.Round(a.HorizontalMarginPx * dpiRatio),
            a.VerticalEdge,
            (int)Math.Round(a.VerticalMarginPx * dpiRatio));
        Point topLeft = scaledAnchor.PredictTopLeft(full, bw, bh);
        return Rectangle.Intersect(new Rectangle(topLeft.X, topLeft.Y, bw, bh), full);
    }
}
