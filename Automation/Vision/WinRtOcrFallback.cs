using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace CustomTouchpad;

internal readonly record struct OcrMatchResult(bool Found, Rectangle ScreenBounds, Point ClickPoint, string MatchedText);
internal readonly record struct OcrWordBox(string Text, double X, double Y, double Width, double Height);

/// <summary>
/// Sıfır-NuGet yerleşik Windows.Media.Ocr son çare kurtarıcısı (LibreAutomate/OcrWin10 kalıbı).
/// Win10 OCR &lt; 50x50 kırpımları sessizce reddettiği için 2x Bicubic büyütme + &gt;= 64x64 padding uygular.
/// </summary>
internal static class WinRtOcrFallback
{
    private static readonly CompareInfo TurkishCompare = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;

    private static string TrimWordPunctuation(string raw)
    {
        string trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0) return trimmed;
        int start = 0;
        while (start < trimmed.Length && (char.IsPunctuation(trimmed[start]) || char.IsSymbol(trimmed[start])))
            start++;
        int end = trimmed.Length - 1;
        while (end >= start && (char.IsPunctuation(trimmed[end]) || char.IsSymbol(trimmed[end])))
            end--;
        return start <= end ? trimmed[start..(end + 1)] : trimmed;
    }

    private static bool TurkishExactWordEquals(string word, string token)
    {
        string a = TrimWordPunctuation(word);
        string b = TrimWordPunctuation(token);
        if (a.Length == 0 || b.Length == 0) return false;
        return TurkishCompare.Compare(a, b, CompareOptions.IgnoreCase) == 0;
    }

    internal static int CountExactWindowMatches(IReadOnlyList<OcrWordBox> words, string needle)
    {
        if (words == null || words.Count == 0 || string.IsNullOrWhiteSpace(needle))
            return 0;
        string[] needleTokens = needle.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int k = needleTokens.Length;
        if (k == 0 || words.Count < k) return 0;
        int count = 0;
        for (int start = 0; start <= words.Count - k; start++)
        {
            bool allExact = true;
            for (int j = 0; j < k; j++)
            {
                if (!TurkishExactWordEquals(words[start + j].Text ?? "", needleTokens[j]))
                {
                    allExact = false;
                    break;
                }
            }
            if (allExact) count++;
        }
        return count;
    }

    internal static bool TryComputeMatchedBounds(
        IReadOnlyList<OcrWordBox> words,
        string needle,
        out double minX,
        out double minY,
        out double maxX,
        out double maxY)
    {
        return TryComputeMatchedBounds(words, needle, out minX, out minY, out maxX, out maxY, out _);
    }

    internal static bool TryComputeMatchedBounds(
        IReadOnlyList<OcrWordBox> words,
        string needle,
        out double minX,
        out double minY,
        out double maxX,
        out double maxY,
        out bool exactMatch)
    {
        minX = double.MaxValue;
        minY = double.MaxValue;
        maxX = 0;
        maxY = 0;
        exactMatch = false;
        if (words == null || words.Count == 0 || string.IsNullOrWhiteSpace(needle))
            return false;

        bool SetSpan(int start, int count, out double oMinX, out double oMinY, out double oMaxX, out double oMaxY)
        {
            oMinX = double.MaxValue;
            oMinY = double.MaxValue;
            oMaxX = 0;
            oMaxY = 0;
            for (int i = start; i < start + count; i++)
            {
                var w = words[i];
                if (w.Width <= 0 || w.Height <= 0) continue;
                if (w.X < oMinX) oMinX = w.X;
                if (w.Y < oMinY) oMinY = w.Y;
                if (w.X + w.Width > oMaxX) oMaxX = w.X + w.Width;
                if (w.Y + w.Height > oMaxY) oMaxY = w.Y + w.Height;
            }
            return oMaxX > oMinX && oMaxY > oMinY;
        }

        string trimmed = needle.Trim();
        string[] needleTokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int k = needleTokens.Length;

        // Geçiş 0: Tam sözcük ardışık pencere (tüm adayları topla; birden fazla tam eşleşme belirsizdir)
        if (k > 0 && words.Count >= k)
        {
            var exactStarts = new List<int>();
            for (int start = 0; start <= words.Count - k; start++)
            {
                bool allExact = true;
                for (int j = 0; j < k; j++)
                {
                    if (!TurkishExactWordEquals(words[start + j].Text ?? "", needleTokens[j]))
                    {
                        allExact = false;
                        break;
                    }
                }
                if (allExact) exactStarts.Add(start);
            }
            if (exactStarts.Count > 1)
                return false;
            if (exactStarts.Count == 1)
            {
                exactMatch = true;
                return SetSpan(exactStarts[0], k, out minX, out minY, out maxX, out maxY);
            }
        }

        // Geçiş 1: Bilinçli içerir — ardışık kelime penceresi
        if (k > 0 && words.Count >= k)
        {
            for (int start = 0; start <= words.Count - k; start++)
            {
                bool allMatch = true;
                for (int j = 0; j < k; j++)
                {
                    if (!WindowsSelectorMatching.TurkishContainsIgnoreCase(words[start + j].Text ?? "", needleTokens[j]))
                    {
                        allMatch = false;
                        break;
                    }
                }
                if (allMatch && SetSpan(start, k, out minX, out minY, out maxX, out maxY))
                    return true;
            }
        }

        // Geçiş 2: En kısa ardışık alt-aralık (boşluklu veya birleşik)
        for (int len = 1; len <= words.Count; len++)
        {
            for (int start = 0; start <= words.Count - len; start++)
            {
                var slice = new string[len];
                for (int j = 0; j < len; j++)
                    slice[j] = words[start + j].Text ?? "";
                string joinedSpace = string.Join(" ", slice);
                string joinedCompact = string.Concat(slice);
                if (WindowsSelectorMatching.TurkishContainsIgnoreCase(joinedSpace, trimmed)
                    || WindowsSelectorMatching.TurkishContainsIgnoreCase(joinedCompact, trimmed))
                {
                    if (SetSpan(start, len, out minX, out minY, out maxX, out maxY))
                        return true;
                }
            }
        }

        // Son çare: birleşik satır metni içeriyorsa tüm satır
        var allWords = new string[words.Count];
        for (int i = 0; i < words.Count; i++)
            allWords[i] = words[i].Text ?? "";
        string fullLine = string.Join(" ", allWords);
        if (WindowsSelectorMatching.TurkishContainsIgnoreCase(fullLine, trimmed))
            return SetSpan(0, words.Count, out minX, out minY, out maxX, out maxY);
        return false;
    }
    internal static OcrMatchResult TryFindTextInFrame(CapturedFrame frame, string expectedText, CancellationToken token)
    {
        if (frame == null || string.IsNullOrWhiteSpace(expectedText))
            return new OcrMatchResult(false, Rectangle.Empty, Point.Empty, "");

        token.ThrowIfCancellationRequested();
        string needle = expectedText.Trim();
        if (needle.Length < 2)
            return new OcrMatchResult(false, Rectangle.Empty, Point.Empty, "");

        try
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                ?? OcrEngine.TryCreateFromLanguage(new Language("tr-TR"))
                ?? OcrEngine.TryCreateFromLanguage(new Language("en-US"));
            if (engine == null)
                return new OcrMatchResult(false, Rectangle.Empty, Point.Empty, "");

            const int scale = 2;
            int scaledW = frame.Width * scale;
            int scaledH = frame.Height * scale;
            int padW = Math.Max(64, scaledW);
            int padH = Math.Max(64, scaledH);

            using var srcBmp = frame.ToBitmap();
            using var upBmp = new Bitmap(padW, padH, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(upBmp))
            {
                g.Clear(Color.FromArgb(255, 32, 34, 37));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(srcBmp, 0, 0, scaledW, scaledH);
            }

            var upFrame = CapturedFrame.FromBitmap(upBmp, new Rectangle(0, 0, padW, padH), frame.DpiScale, "OcrUpscale");
            var buffer = upFrame.BgraPixels.AsBuffer();
            using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                padW,
                padH,
                BitmapAlphaMode.Premultiplied);

            token.ThrowIfCancellationRequested();
            var ocrResult = engine.RecognizeAsync(softwareBitmap).AsTask(token).GetAwaiter().GetResult();
            if (ocrResult == null || ocrResult.Lines.Count == 0)
                return new OcrMatchResult(false, Rectangle.Empty, Point.Empty, "");

            int totalExactMatches = 0;
            OcrMatchResult? exactHit = null;
            OcrMatchResult? substringHit = null;

            foreach (var line in ocrResult.Lines)
            {
                if (string.IsNullOrWhiteSpace(line.Text)) continue;
                if (!WindowsSelectorMatching.TurkishContainsIgnoreCase(line.Text, needle)) continue;

                var wordBoxes = new OcrWordBox[line.Words.Count];
                for (int i = 0; i < line.Words.Count; i++)
                {
                    var word = line.Words[i];
                    var r = word.BoundingRect;
                    wordBoxes[i] = new OcrWordBox(word.Text ?? "", r.X, r.Y, r.Width, r.Height);
                }

                int lineExactCount = CountExactWindowMatches(wordBoxes, needle);
                if (lineExactCount > 0)
                {
                    totalExactMatches += lineExactCount;
                    if (totalExactMatches > 1)
                        return new OcrMatchResult(false, Rectangle.Empty, Point.Empty, "");
                }

                if (!TryComputeMatchedBounds(wordBoxes, needle, out double minX, out double minY, out double maxX, out double maxY, out bool isExact))
                    continue;

                int lx = Math.Clamp((int)Math.Floor(minX / scale), 0, Math.Max(0, frame.Width - 1));
                int ly = Math.Clamp((int)Math.Floor(minY / scale), 0, Math.Max(0, frame.Height - 1));
                int lw = Math.Clamp((int)Math.Ceiling((maxX - minX) / scale), 4, Math.Max(4, frame.Width - lx));
                int lh = Math.Clamp((int)Math.Ceiling((maxY - minY) / scale), 4, Math.Max(4, frame.Height - ly));

                var screenBounds = new Rectangle(frame.Bounds.X + lx, frame.Bounds.Y + ly, lw, lh);
                var clickPt = new Point(screenBounds.Left + screenBounds.Width / 2, screenBounds.Top + screenBounds.Height / 2);
                var candidate = new OcrMatchResult(true, screenBounds, clickPt, line.Text);

                if (isExact)
                    exactHit = candidate;
                else
                    substringHit ??= candidate;
            }

            if (totalExactMatches > 1)
                return new OcrMatchResult(false, Rectangle.Empty, Point.Empty, "");
            if (exactHit.HasValue)
                return exactHit.Value;
            if (substringHit.HasValue)
                return substringHit.Value;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            MacroTrace.Warn("driver", "ocr.fallback-error", "Built-in OCR fallback did not complete.", error: ex);
        }
        return new OcrMatchResult(false, Rectangle.Empty, Point.Empty, "");
    }
}
