using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;

namespace CustomTouchpad;

/// <summary>Atomically persists image templates on disk and computes their color and edge summaries.</summary>
public sealed class ImageTemplateStore
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public string RootDirectory { get; }

    public ImageTemplateStore(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("Şablon kök dizini boş olamaz.", nameof(rootDirectory));
        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    public static string DefaultRootForSettings(string settingsFilePath)
    {
        if (string.IsNullOrWhiteSpace(settingsFilePath))
            throw new ArgumentException("Ayarlar dosya yolu boş olamaz.", nameof(settingsFilePath));
        string full = Path.GetFullPath(settingsFilePath);
        string dir = Path.GetDirectoryName(full) ?? Environment.CurrentDirectory;
        return Path.Combine(dir, "sablonlar");
    }

    public ImageTemplate CreateFromCapture(
        CapturedFrame windowFrame,
        Rectangle localButtonRect,
        string name,
        bool censored = false,
        string? appHint = null,
        MatchingPolicy? matching = null,
        SearchScopePolicy? searchScope = null,
        DisambiguationPolicy? disambiguation = null,
        double clickOffsetRatioX = 0.5,
        double clickOffsetRatioY = 0.5,
        AppWindowState? recordedWindowState = null)
    {
        ArgumentNullException.ThrowIfNull(windowFrame);
        ValidateName(name);
        if (localButtonRect.Width < 4 || localButtonRect.Height < 4)
            throw new ArgumentOutOfRangeException(nameof(localButtonRect), "Buton seçimi en az 4x4 piksel olmalı.");

        var fullWindow = new Rectangle(0, 0, windowFrame.Width, windowFrame.Height);
        if (!fullWindow.Contains(localButtonRect))
            throw new ArgumentOutOfRangeException(nameof(localButtonRect), "Buton seçimi yakalanan pencere sınırlarının dışında.");

        var buttonFrame = windowFrame.Crop(localButtonRect);
        string id = AllocateId();
        string dir = GetTemplateDirectory(id);
        Directory.CreateDirectory(dir);

        var anchor = TemplateAnchor.FromLocalRect(localButtonRect, windowFrame.Width, windowFrame.Height);
        var ratioRect = NormalizedRect.FromPixelRect(localButtonRect, windowFrame.Width, windowFrame.Height);
        var geometry = new TemplateGeometry(
            buttonFrame.Width,
            buttonFrame.Height,
            double.IsFinite(clickOffsetRatioX) ? Math.Clamp(clickOffsetRatioX, 0, 1) : 0.5,
            double.IsFinite(clickOffsetRatioY) ? Math.Clamp(clickOffsetRatioY, 0, 1) : 0.5,
            windowFrame.Width,
            windowFrame.Height,
            windowFrame.DpiScale,
            ratioRect,
            anchor);

        var colorRegions = ComputeColorRegions5(buttonFrame, new Rectangle(0, 0, buttonFrame.Width, buttonFrame.Height));
        ulong edgeHash = ComputeStructuralEdgeHash8x8(windowFrame, localButtonRect);

        const string buttonFile = "button.png";
        const string previewFile = "preview.png";
        string? contextFile = censored ? null : "context.png";

        WriteAtomicBytes(Path.Combine(dir, buttonFile), buttonFrame.EncodePng());
        if (!censored)
            WriteAtomicBytes(Path.Combine(dir, contextFile!), windowFrame.EncodePng());

        byte[] previewBytes = RenderPreviewPng(windowFrame, buttonFrame, localButtonRect, censored);
        WriteAtomicBytes(Path.Combine(dir, previewFile), previewBytes);

        var now = DateTime.UtcNow;
        var template = new ImageTemplate
        {
            SchemaVersion = 1,
            Id = id,
            Name = name.Trim(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            AppHint = string.IsNullOrWhiteSpace(appHint) ? null : appHint.Trim(),
            Geometry = geometry,
            Context = new TemplateContext(censored, contextFile, previewFile, edgeHash, colorRegions),
            Variants = new[]
            {
                new TemplateVariant("primary", buttonFile, null, buttonFrame.Width, buttonFrame.Height)
            },
            Matching = matching ?? new MatchingPolicy(),
            SearchScope = searchScope ?? new SearchScopePolicy(),
            Disambiguation = disambiguation ?? new DisambiguationPolicy(),
            RecordedWindowState = recordedWindowState
        };

        Save(template);
        return template;
    }

    public ImageTemplate ReplaceFromCapture(
        string id,
        CapturedFrame windowFrame,
        Rectangle localButtonRect,
        string? nameOverride = null,
        bool? censoredOverride = null,
        string? appHintOverride = null,
        AppWindowState? recordedWindowState = null)
    {
        ArgumentNullException.ThrowIfNull(windowFrame);
        var existing = Get(id) ?? throw new InvalidOperationException($"Güncellenecek şablon bulunamadı: {id}");

        string nextName = !string.IsNullOrWhiteSpace(nameOverride) ? nameOverride.Trim() : existing.Name;
        ValidateName(nextName);
        if (localButtonRect.Width < 4 || localButtonRect.Height < 4)
            throw new ArgumentOutOfRangeException(nameof(localButtonRect), "Buton seçimi en az 4x4 piksel olmalı.");

        var fullWindow = new Rectangle(0, 0, windowFrame.Width, windowFrame.Height);
        if (!fullWindow.Contains(localButtonRect))
            throw new ArgumentOutOfRangeException(nameof(localButtonRect), "Buton seçimi yakalanan pencere sınırlarının dışında.");

        var buttonFrame = windowFrame.Crop(localButtonRect);
        string dir = GetTemplateDirectory(existing.Id);
        Directory.CreateDirectory(dir);

        var anchor = TemplateAnchor.FromLocalRect(localButtonRect, windowFrame.Width, windowFrame.Height);
        var ratioRect = NormalizedRect.FromPixelRect(localButtonRect, windowFrame.Width, windowFrame.Height);
        var geometry = new TemplateGeometry(
            buttonFrame.Width,
            buttonFrame.Height,
            existing.Geometry.ClickOffsetRatioX,
            existing.Geometry.ClickOffsetRatioY,
            windowFrame.Width,
            windowFrame.Height,
            windowFrame.DpiScale,
            ratioRect,
            anchor);

        var colorRegions = ComputeColorRegions5(buttonFrame, new Rectangle(0, 0, buttonFrame.Width, buttonFrame.Height));
        ulong edgeHash = ComputeStructuralEdgeHash8x8(windowFrame, localButtonRect);

        bool censored = censoredOverride ?? existing.Context.Censored;
        const string buttonFile = "button.png";
        const string previewFile = "preview.png";
        string? contextFile = censored ? null : "context.png";

        WriteAtomicBytes(Path.Combine(dir, buttonFile), buttonFrame.EncodePng());
        string contextPath = Path.Combine(dir, "context.png");
        if (censored)
        {
            if (File.Exists(contextPath))
            {
                try
                {
                    File.Delete(contextPath);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Warn("vision", "template.delete-context", "Sansürlü şablona geçerken eski context.png silinemedi.", new { id = existing.Id }, ex);
                }
            }
        }
        else
        {
            WriteAtomicBytes(contextPath, windowFrame.EncodePng());
        }

        byte[] previewBytes = RenderPreviewPng(windowFrame, buttonFrame, localButtonRect, censored);
        WriteAtomicBytes(Path.Combine(dir, previewFile), previewBytes);

        var updated = existing with
        {
            Name = nextName,
            UpdatedAtUtc = DateTime.UtcNow,
            AppHint = !string.IsNullOrWhiteSpace(appHintOverride) ? appHintOverride.Trim() : existing.AppHint,
            Geometry = geometry,
            Context = new TemplateContext(censored, contextFile, previewFile, edgeHash, colorRegions),
            Variants = new[]
            {
                new TemplateVariant("primary", buttonFile, null, buttonFrame.Width, buttonFrame.Height)
            },
            RecordedWindowState = recordedWindowState ?? existing.RecordedWindowState
        };

        Save(updated);
        return updated;
    }

    public ImageTemplate UpdateClickOffset(string id, double clickOffsetRatioX, double clickOffsetRatioY)
    {
        var existing = Get(id) ?? throw new InvalidOperationException($"Template not found: {id}");
        double rx = double.IsFinite(clickOffsetRatioX) ? Math.Clamp(clickOffsetRatioX, 0.0, 1.0) : 0.5;
        double ry = double.IsFinite(clickOffsetRatioY) ? Math.Clamp(clickOffsetRatioY, 0.0, 1.0) : 0.5;
        var updated = existing with
        {
            UpdatedAtUtc = DateTime.UtcNow,
            Geometry = existing.Geometry with
            {
                ClickOffsetRatioX = rx,
                ClickOffsetRatioY = ry
            }
        };
        Save(updated);
        return updated;
    }

    public ImageTemplate ImportFromPng(
        string pngPath,
        string name,
        string? appHint = null,
        MatchingPolicy? matching = null,
        SearchScopePolicy? searchScope = null,
        DisambiguationPolicy? disambiguation = null)
    {
        if (string.IsNullOrWhiteSpace(pngPath) || !File.Exists(pngPath))
            throw new FileNotFoundException("İçe aktarılacak PNG dosyası bulunamadı.", pngPath);

        using var bitmap = new Bitmap(pngPath);
        var frame = CapturedFrame.FromBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height), 1.0f, "Import.Png");
        return ImportFromFrame(frame, name, appHint, matching, searchScope, disambiguation);
    }

    public ImageTemplate ImportFromFrame(
        CapturedFrame buttonFrame,
        string name,
        string? appHint = null,
        MatchingPolicy? matching = null,
        SearchScopePolicy? searchScope = null,
        DisambiguationPolicy? disambiguation = null)
    {
        ArgumentNullException.ThrowIfNull(buttonFrame);
        return CreateFromCapture(
            buttonFrame,
            new Rectangle(0, 0, buttonFrame.Width, buttonFrame.Height),
            name,
            censored: true,
            appHint: appHint,
            matching: matching,
            searchScope: searchScope ?? new SearchScopePolicy { Mode = SearchScopeMode.VirtualDesktop },
            disambiguation: disambiguation);
    }

    public void Save(ImageTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        ValidateId(template.Id);
        string dir = GetTemplateDirectory(template.Id);
        Directory.CreateDirectory(dir);
        string json = JsonSerializer.Serialize(template, JsonOptions);
        WriteAtomicText(Path.Combine(dir, "template.json"), json);
    }

    public IReadOnlyList<ImageTemplate> List()
    {
        if (!Directory.Exists(RootDirectory))
            return Array.Empty<ImageTemplate>();

        var result = new List<ImageTemplate>();
        foreach (string dir in Directory.EnumerateDirectories(RootDirectory))
        {
            string metaPath = Path.Combine(dir, "template.json");
            if (!File.Exists(metaPath))
                continue;
            try
            {
                string json = File.ReadAllText(metaPath, System.Text.Encoding.UTF8);
                var tpl = JsonSerializer.Deserialize<ImageTemplate>(json, JsonOptions);
                if (tpl != null && !string.IsNullOrWhiteSpace(tpl.Id) && tpl.Geometry != null && tpl.Context != null && tpl.Variants.Count > 0)
                    result.Add(tpl);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Skip corrupt or partial template folders without failing the listing.
                MacroTrace.Warn("vision", "template.list-read", "Bozuk veya okunamayan şablon atlandı.", new { folder = Path.GetFileName(dir) }, ex);
            }
        }

        result.Sort((a, b) => b.CreatedAtUtc.CompareTo(a.CreatedAtUtc));
        return result;
    }

    public ImageTemplate? Get(string id)
    {
        if (!TryValidateId(id))
            return null;

        string metaPath = Path.Combine(GetTemplateDirectory(id), "template.json");
        if (!File.Exists(metaPath))
            return null;

        try
        {
            string json = File.ReadAllText(metaPath, System.Text.Encoding.UTF8);
            var tpl = JsonSerializer.Deserialize<ImageTemplate>(json, JsonOptions);
            return tpl != null && tpl.Geometry != null && tpl.Context != null ? tpl : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Warn("vision", "template.get-read", "Şablon meta verisi okunamadı.", new { id }, ex);
            return null;
        }
    }

    public CapturedFrame LoadButtonFrame(string id)
    {
        var tpl = Get(id) ?? throw new InvalidOperationException($"Şablon bulunamadı: {id}");
        if (tpl.Variants.Count == 0)
            throw new InvalidOperationException($"Şablon görsel varyantı eksik: {id}");

        string pngPath = ResolveSafeChildPath(id, tpl.Variants[0].PngFile);
        if (!File.Exists(pngPath))
            throw new FileNotFoundException("Şablon buton görseli bulunamadı.", pngPath);

        using var bitmap = new Bitmap(pngPath);
        return CapturedFrame.FromBitmap(
            bitmap,
            new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            tpl.Geometry.CaptureDpiScale,
            "TemplateStore.ButtonPng");
    }

    public byte[]? ReadPreviewPng(string id)
    {
        var tpl = Get(id);
        if (tpl == null)
            return null;

        string? file = tpl.Context.PreviewPngFile ?? tpl.Variants.FirstOrDefault()?.PngFile;
        if (string.IsNullOrWhiteSpace(file))
            return null;

        string fullPath = ResolveSafeChildPath(id, file);
        return File.Exists(fullPath) ? File.ReadAllBytes(fullPath) : null;
    }

    public bool Delete(string id)
    {
        if (!TryValidateId(id))
            return false;

        string dir = GetTemplateDirectory(id);
        if (!Directory.Exists(dir))
            return false;

        Directory.Delete(dir, recursive: true);
        return true;
    }

    /// <summary>Computes BT.601 Cb/Cr averages for the 4 corners and center.</summary>
    public static ColorRegionSummary ComputeColorRegions5(CapturedFrame frame, Rectangle localRect)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var full = new Rectangle(0, 0, frame.Width, frame.Height);
        var roi = Rectangle.Intersect(localRect, full);
        if (roi.Width <= 0 || roi.Height <= 0)
            return new ColorRegionSummary(new float[5], new float[5], 0f);

        int halfW = Math.Max(1, roi.Width / 2);
        int halfH = Math.Max(1, roi.Height / 2);
        int centerW = Math.Max(1, roi.Width / 2);
        int centerH = Math.Max(1, roi.Height / 2);

        Span<Rectangle> regions =
        [
            new Rectangle(roi.X, roi.Y, halfW, halfH),
            new Rectangle(roi.Right - halfW, roi.Y, halfW, halfH),
            new Rectangle(roi.X, roi.Bottom - halfH, halfW, halfH),
            new Rectangle(roi.Right - halfW, roi.Bottom - halfH, halfW, halfH),
            new Rectangle(roi.X + (roi.Width - centerW) / 2, roi.Y + (roi.Height - centerH) / 2, centerW, centerH)
        ];

        var cb = new float[5];
        var cr = new float[5];
        double chromaSum = 0;

        for (int i = 0; i < 5; i++)
        {
            var r = regions[i];
            double sumCb = 0;
            double sumCr = 0;
            long count = 0;

            for (int y = r.Top; y < r.Bottom; y++)
            {
                var row = frame.GetRowSpan(y);
                for (int x = r.Left; x < r.Right; x++)
                {
                    int idx = x * 4;
                    float b = row[idx];
                    float g = row[idx + 1];
                    float red = row[idx + 2];

                    double pCb = 128.0 - 0.168736 * red - 0.331264 * g + 0.5 * b;
                    double pCr = 128.0 + 0.5 * red - 0.418688 * g - 0.081312 * b;
                    sumCb += pCb;
                    sumCr += pCr;
                    count++;
                }
            }

            if (count > 0)
            {
                cb[i] = (float)(sumCb / count);
                cr[i] = (float)(sumCr / count);
                double dCb = cb[i] - 128.0;
                double dCr = cr[i] - 128.0;
                chromaSum += Math.Sqrt(dCb * dCb + dCr * dCr);
            }
            else
            {
                cb[i] = 128f;
                cr[i] = 128f;
            }
        }

        return new ColorRegionSummary(cb, cr, (float)(chromaSum / 5.0));
    }

    public static float ComputeColorDelta(ColorRegionSummary a, ColorRegionSummary b)
    {
        if (a?.Cb == null || a.Cr == null || b?.Cb == null || b.Cr == null || a.Cb.Length < 5 || b.Cb.Length < 5)
            return float.MaxValue;

        double total = 0;
        for (int i = 0; i < 5; i++)
        {
            double dCb = a.Cb[i] - b.Cb[i];
            double dCr = a.Cr[i] - b.Cr[i];
            total += Math.Sqrt(dCb * dCb + dCr * dCr);
        }
        return (float)(total / 5.0);
    }

    /// <summary>Builds a non-reversible 64-bit (8x8) gradient-energy fingerprint of the button and immediate margin.</summary>
    public static ulong ComputeStructuralEdgeHash8x8(CapturedFrame frame, Rectangle localButtonRect)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var full = new Rectangle(0, 0, frame.Width, frame.Height);
        var expanded = Rectangle.Inflate(localButtonRect, localButtonRect.Width / 2, localButtonRect.Height / 2);
        var roi = Rectangle.Intersect(expanded, full);
        if (roi.Width < 3 || roi.Height < 3)
            roi = Rectangle.Intersect(localButtonRect, full);
        if (roi.Width < 2 || roi.Height < 2)
            return 0UL;

        var cellSums = new double[64];
        var cellCounts = new int[64];

        for (int y = roi.Top; y < roi.Bottom; y++)
        {
            int cy = Math.Clamp((int)((y - roi.Top) * 8L / Math.Max(1, roi.Height)), 0, 7);
            int yPrev = Math.Max(roi.Top, y - 1);
            int yNext = Math.Min(roi.Bottom - 1, y + 1);
            var row = frame.GetRowSpan(y);
            var rowPrev = frame.GetRowSpan(yPrev);
            var rowNext = frame.GetRowSpan(yNext);

            for (int x = roi.Left; x < roi.Right; x++)
            {
                int cx = Math.Clamp((int)((x - roi.Left) * 8L / Math.Max(1, roi.Width)), 0, 7);
                int xPrev = Math.Max(roi.Left, x - 1);
                int xNext = Math.Min(roi.Right - 1, x + 1);

                double gx = LumaAt(row, xNext) - LumaAt(row, xPrev);
                double gy = LumaAt(rowNext, x) - LumaAt(rowPrev, x);
                double mag = Math.Abs(gx) + Math.Abs(gy);

                int cell = cy * 8 + cx;
                cellSums[cell] += mag;
                cellCounts[cell]++;
            }
        }

        var cellMeans = new double[64];
        double totalMean = 0;
        for (int i = 0; i < 64; i++)
        {
            cellMeans[i] = cellCounts[i] > 0 ? cellSums[i] / cellCounts[i] : 0;
            totalMean += cellMeans[i];
        }
        double threshold = totalMean / 64.0;

        ulong hash = 0;
        for (int i = 0; i < 64; i++)
        {
            if (cellMeans[i] > threshold)
                hash |= 1UL << i;
        }
        return hash;
    }

    private static double LumaAt(ReadOnlySpan<byte> row, int x)
    {
        int idx = x * 4;
        return 0.114 * row[idx] + 0.587 * row[idx + 1] + 0.299 * row[idx + 2];
    }

    private static byte[] RenderPreviewPng(CapturedFrame windowFrame, CapturedFrame buttonFrame, Rectangle localButtonRect, bool censored)
    {
        const int maxWidth = 320;
        double scale = windowFrame.Width > maxWidth ? maxWidth / (double)windowFrame.Width : 1.0;
        int outW = Math.Max(64, (int)Math.Round(windowFrame.Width * scale));
        int outH = Math.Max(48, (int)Math.Round(windowFrame.Height * scale));

        using var canvas = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var scaledBtnRect = new RectangleF(
                (float)(localButtonRect.X * scale),
                (float)(localButtonRect.Y * scale),
                Math.Max(4f, (float)(localButtonRect.Width * scale)),
                Math.Max(4f, (float)(localButtonRect.Height * scale)));

            if (censored)
            {
                g.Clear(Color.FromArgb(22, 25, 34));
                using (var gridPen = new Pen(Color.FromArgb(40, 255, 255, 255), 1f))
                {
                    for (int gx = 32; gx < outW; gx += 32)
                        g.DrawLine(gridPen, gx, 0, gx, outH);
                    for (int gy = 32; gy < outH; gy += 32)
                        g.DrawLine(gridPen, 0, gy, outW, gy);
                }

                using var btnBmp = buttonFrame.ToBitmap();
                g.DrawImage(btnBmp, scaledBtnRect);
            }
            else
            {
                using var winBmp = windowFrame.ToBitmap();
                g.DrawImage(winBmp, 0, 0, outW, outH);
            }

            using var highlight = new Pen(Color.FromArgb(230, 56, 189, 248), 2f);
            g.DrawRectangle(highlight, scaledBtnRect.X, scaledBtnRect.Y, scaledBtnRect.Width, scaledBtnRect.Height);
        }

        using var ms = new MemoryStream();
        canvas.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private string AllocateId()
    {
        string baseId = $"tpl_{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid().ToString("N")[..6]}";
        while (Directory.Exists(GetTemplateDirectory(baseId)))
            baseId = $"tpl_{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid().ToString("N")[..8]}";
        return baseId;
    }

    private string GetTemplateDirectory(string id) => Path.Combine(RootDirectory, id);

    private string ResolveSafeChildPath(string id, string relativeFile)
    {
        ValidateId(id);
        string dir = Path.GetFullPath(GetTemplateDirectory(id));
        string combined = Path.GetFullPath(Path.Combine(dir, relativeFile));
        if (!combined.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Geçersiz şablon dosya yolu.");
        return combined;
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120)
            throw new ArgumentException("Şablon adı 1..120 karakter arasında olmalı.", nameof(name));
    }

    private static void ValidateId(string id)
    {
        if (!TryValidateId(id))
            throw new ArgumentException("Geçersiz şablon kimliği.", nameof(id));
    }

    private static bool TryValidateId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 80)
            return false;
        foreach (char c in id)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-'))
                return false;
        }
        return true;
    }

    private static void WriteAtomicText(string path, string content)
        => WriteAtomicBytes(path, System.Text.Encoding.UTF8.GetBytes(content));

    private static void WriteAtomicBytes(string path, byte[] bytes)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }
}
