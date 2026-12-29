#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace CustomTouchpad;

/// <summary>
/// Separate persistent JSONL history log for clipboard captures (independent of MacroTrace).
/// Only called AFTER Win32ClipboardBackend privacy filtering succeeds.
/// Supports log rotation (5 MB), age retention (14 days), and optional image saving (50 files / 100 MB).
/// </summary>
internal readonly record struct ClipboardHistoryClearResult(bool Ok, int DeletedCount, int FailedCount, string Message);

internal sealed class ClipboardHistoryLog
{
    public const long DefaultMaxLogBytes = 5L << 20;      // 5 MB
    public const int DefaultRetentionDays = 14;           // 14 days
    public const int DefaultMaxImages = 50;               // 50 files
    public const long DefaultMaxImageBytes = 100L << 20;  // 100 MB

    private readonly string _baseDir;
    private readonly long _maxLogBytes;
    private readonly int _retentionDays;
    private readonly int _maxImages;
    private readonly long _maxImageBytes;
    private readonly Func<DateTime> _utcNow;
    private readonly object _sync = new();

    private static readonly object DefaultLock = new();
    private static ClipboardHistoryLog? _defaultInstance;

    public static string ResolveDefaultDirectory()
    {
        string? settingsDir = Path.GetDirectoryName(AyarlarYoneticisi.DosyaYolu);
        if (!string.IsNullOrWhiteSpace(settingsDir))
            return settingsDir;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CustomTouchpad");
    }

    public static ClipboardHistoryLog Default
    {
        get
        {
            string dir = ResolveDefaultDirectory();
            lock (DefaultLock)
            {
                if (_defaultInstance == null || !string.Equals(_defaultInstance.BaseDirectory, dir, StringComparison.OrdinalIgnoreCase))
                    _defaultInstance = new ClipboardHistoryLog(dir);
                return _defaultInstance;
            }
        }
    }

    public string BaseDirectory => _baseDir;
    public string LogFilePath => Path.Combine(_baseDir, "pano-gecmisi.jsonl");
    public string ImageDirPath => Path.Combine(_baseDir, "pano-gecmisi-gorsel");

    public ClipboardHistoryLog(
        string baseDir,
        long maxLogBytes = DefaultMaxLogBytes,
        int retentionDays = DefaultRetentionDays,
        int maxImages = DefaultMaxImages,
        long maxImageBytes = DefaultMaxImageBytes,
        Func<DateTime>? utcNow = null)
    {
        _baseDir = string.IsNullOrWhiteSpace(baseDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CustomTouchpad")
            : baseDir;
        _maxLogBytes = maxLogBytes > 0 ? maxLogBytes : DefaultMaxLogBytes;
        _retentionDays = retentionDays > 0 ? retentionDays : DefaultRetentionDays;
        _maxImages = maxImages > 0 ? maxImages : DefaultMaxImages;
        _maxImageBytes = maxImageBytes > 0 ? maxImageBytes : DefaultMaxImageBytes;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public void Record(
        int slot,
        ClipboardSlotSource source,
        IReadOnlyDictionary<string, byte[]> formats,
        ClipboardSlotPreview preview,
        bool saveImages)
    {
        if (formats == null || formats.Count == 0) return;
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(_baseDir);
                DateTime now = _utcNow();
                string content = BuildContentSummary(formats, preview, saveImages, now);
                RotateAndPruneLogs(now);

                var entry = new
                {
                    t = now.ToString("O"),
                    slot,
                    source = source.ToString(),
                    kind = preview.Kind,
                    content
                };
                string line = JsonSerializer.Serialize(entry) + "\n";
                File.AppendAllText(LogFilePath, line, new UTF8Encoding(false));
            }
            catch
            {
                // History logging must never disrupt clipboard actions.
            }
        }
    }

    public ClipboardHistoryClearResult ClearAll()
    {
        lock (_sync)
        {
            int deleted = 0;
            int failed = 0;
            try
            {
                if (Directory.Exists(_baseDir))
                {
                    foreach (var file in Directory.GetFiles(_baseDir, "pano-gecmisi*.jsonl"))
                    {
                        try { File.Delete(file); deleted++; }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
                    }
                }
                if (Directory.Exists(ImageDirPath))
                {
                    foreach (var file in Directory.GetFiles(ImageDirPath, "*"))
                    {
                        try { File.Delete(file); deleted++; }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }

            if (failed == 0)
            {
                return new(true, deleted, 0, deleted == 0
                    ? "Clipboard history log is already empty."
                    : "Clipboard history log cleared.");
            }
            return new(false, deleted, failed, deleted > 0
                ? $"Cleared {deleted} history file(s), but {failed} file(s) could not be deleted (in use or locked)."
                : $"Could not delete {failed} clipboard history file(s) (in use or locked).");
        }
    }

    public bool OpenLocation()
    {
        try
        {
            Directory.CreateDirectory(_baseDir);
            string target = File.Exists(LogFilePath) ? LogFilePath : _baseDir;
            Process.Start(new ProcessStartInfo
            {
                FileName = File.Exists(LogFilePath) ? "explorer.exe" : target,
                Arguments = File.Exists(LogFilePath) ? $"/select,\"{LogFilePath}\"" : "",
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private string BuildContentSummary(
        IReadOnlyDictionary<string, byte[]> formats,
        ClipboardSlotPreview preview,
        bool saveImages,
        DateTime now)
    {
        if (formats.TryGetValue(Win32ClipboardBackend.FormatFileList, out var dropBytes) && dropBytes is { Length: > 20 })
        {
            var files = ParseDropFiles(dropBytes);
            if (files.Count > 0) return string.Join("; ", files);
        }

        if (formats.TryGetValue(Win32ClipboardBackend.FormatUnicodeText, out var textBytes) && textBytes is { Length: > 0 })
        {
            return Encoding.Unicode.GetString(textBytes).TrimEnd('\0');
        }

        bool hasImage = formats.ContainsKey(Win32ClipboardBackend.FormatPng)
            || formats.ContainsKey(Win32ClipboardBackend.FormatDib)
            || formats.ContainsKey(Win32ClipboardBackend.FormatDibV5);
        if (hasImage)
        {
            var (w, h) = ReadImageDimensions(formats, preview);
            long kb = Math.Max(1, (preview.Bytes + 1023) / 1024);
            if (saveImages && TrySaveImagePng(formats, now, out string savedPath))
                return savedPath;
            return $"[image: {w}x{h}, {kb} KB]";
        }

        return string.IsNullOrEmpty(preview.TextPreview) ? preview.Kind : preview.TextPreview;
    }

    private bool TrySaveImagePng(IReadOnlyDictionary<string, byte[]> formats, DateTime now, out string savedPath)
    {
        savedPath = "";
        try
        {
            byte[]? pngBytes = null;
            if (formats.TryGetValue(Win32ClipboardBackend.FormatPng, out var rawPng) && rawPng is { Length: > 0 })
            {
                pngBytes = rawPng;
            }
            else if (formats.TryGetValue(Win32ClipboardBackend.FormatDib, out var dib) && dib is { Length: > 40 })
            {
                pngBytes = ConvertDibToPng(dib);
            }
            else if (formats.TryGetValue(Win32ClipboardBackend.FormatDibV5, out var dib5) && dib5 is { Length: > 40 })
            {
                pngBytes = ConvertDibToPng(dib5);
            }

            if (pngBytes == null || pngBytes.Length == 0) return false;

            Directory.CreateDirectory(ImageDirPath);
            string fileName = $"{now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..6]}.png";
            savedPath = Path.Combine(ImageDirPath, fileName);
            File.WriteAllBytes(savedPath, pngBytes);
            EnforceImageQuota();
            return true;
        }
        catch
        {
            savedPath = "";
            return false;
        }
    }

    private void EnforceImageQuota()
    {
        if (!Directory.Exists(ImageDirPath)) return;
        var files = Directory.GetFiles(ImageDirPath, "*.png")
            .Select(p => new FileInfo(p))
            .OrderBy(f => f.LastWriteTimeUtc)
            .ThenBy(f => f.Name, StringComparer.Ordinal)
            .ToList();

        long totalBytes = files.Sum(f => f.Length);
        int idx = 0;
        while ((files.Count - idx > _maxImages || totalBytes > _maxImageBytes) && idx < files.Count)
        {
            var victim = files[idx++];
            try
            {
                totalBytes -= victim.Length;
                victim.Delete();
            }
            catch
            {
            }
        }
    }

    private void RotateAndPruneLogs(DateTime now)
    {
        if (File.Exists(LogFilePath))
        {
            var fi = new FileInfo(LogFilePath);
            if (fi.Length >= _maxLogBytes)
            {
                string rotated = Path.Combine(_baseDir, $"pano-gecmisi-{now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..4]}.jsonl");
                try { File.Move(LogFilePath, rotated, overwrite: false); } catch { }
            }
        }

        if (!Directory.Exists(_baseDir)) return;
        DateTime cutoff = now.AddDays(-_retentionDays);
        foreach (var path in Directory.GetFiles(_baseDir, "pano-gecmisi-*.jsonl"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) < cutoff)
                    File.Delete(path);
            }
            catch
            {
            }
        }
    }

    private static (int W, int H) ReadImageDimensions(IReadOnlyDictionary<string, byte[]> formats, ClipboardSlotPreview preview)
    {
        if (formats.TryGetValue(Win32ClipboardBackend.FormatPng, out var png) && png is { Length: >= 24 })
        {
            int w = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            int h = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
            if (w > 0 && h > 0) return (w, h);
        }
        if (formats.TryGetValue(Win32ClipboardBackend.FormatDib, out var dib) && dib is { Length: >= 12 })
        {
            int w = BitConverter.ToInt32(dib, 4);
            int h = Math.Abs(BitConverter.ToInt32(dib, 8));
            if (w > 0 && h > 0) return (w, h);
        }
        if (formats.TryGetValue(Win32ClipboardBackend.FormatDibV5, out var dib5) && dib5 is { Length: >= 12 })
        {
            int w = BitConverter.ToInt32(dib5, 4);
            int h = Math.Abs(BitConverter.ToInt32(dib5, 8));
            if (w > 0 && h > 0) return (w, h);
        }
        if (preview.Thumbnail != null)
        {
            try { return (preview.Thumbnail.Width, preview.Thumbnail.Height); }
            catch { }
        }
        return (0, 0);
    }

    private static byte[]? ConvertDibToPng(byte[] dib)
    {
        try
        {
            if (dib.Length < 40) return null;
            int headerSize = BitConverter.ToInt32(dib, 0);
            int bitCount = BitConverter.ToUInt16(dib, 14);
            int clrUsed = BitConverter.ToInt32(dib, 32);
            int colorTableBytes = clrUsed > 0
                ? clrUsed * 4
                : bitCount <= 8 ? (1 << bitCount) * 4 : 0;
            int offset = 14 + headerSize + colorTableBytes;
            byte[] bmp = new byte[14 + dib.Length];
            bmp[0] = (byte)'B';
            bmp[1] = (byte)'M';
            BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
            BitConverter.GetBytes(Math.Clamp(offset, 54, bmp.Length)).CopyTo(bmp, 10);
            Buffer.BlockCopy(dib, 0, bmp, 14, dib.Length);

            using var bmpMs = new MemoryStream(bmp);
            using var img = Image.FromStream(bmpMs);
            using var pngMs = new MemoryStream();
            img.Save(pngMs, ImageFormat.Png);
            return pngMs.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static List<string> ParseDropFiles(byte[] dropBytes)
    {
        var files = new List<string>();
        if (dropBytes.Length < 20) return files;
        int offset = BitConverter.ToInt32(dropBytes, 0);
        bool isWide = BitConverter.ToInt32(dropBytes, 16) != 0;
        if (offset < 20 || offset >= dropBytes.Length) return files;
        if (isWide)
        {
            string raw = Encoding.Unicode.GetString(dropBytes, offset, dropBytes.Length - offset);
            foreach (var part in raw.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                files.Add(part);
        }
        else
        {
            string raw = Encoding.Default.GetString(dropBytes, offset, dropBytes.Length - offset);
            foreach (var part in raw.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                files.Add(part);
        }
        return files;
    }
}
