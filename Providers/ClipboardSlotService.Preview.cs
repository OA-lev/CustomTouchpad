using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

internal sealed partial class ClipboardSlotService
{
    public string? GetImageDataUrl(int slot)
    {
        ValidateSlot(slot);
        const int MaxInlineImageBytes = 2 * 1024 * 1024;
        lock (_sync)
        {
            var data = _slots[slot - 1];
            if (data == null) return null;

            if (data.Formats.TryGetValue(Win32ClipboardBackend.FormatPng, out var pngBytes) && pngBytes != null && pngBytes.Length > 0 && pngBytes.Length <= MaxInlineImageBytes)
            {
                return "data:image/png;base64," + Convert.ToBase64String(pngBytes);
            }

            if (data.Preview.Thumbnail != null)
            {
                try
                {
                    using var ms = new MemoryStream();
                    data.Preview.Thumbnail.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    if (ms.Length > 0 && ms.Length <= MaxInlineImageBytes)
                    {
                        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
                    }
                }
                catch
                {
                    return null;
                }
            }

            return null;
        }
    }

    private AutomationActionResult StoreFromClipboard(
        int slot,
        ClipboardSlotSource source = ClipboardSlotSource.Manual,
        bool suppressToast = false,
        long expectedVersion = -1,
        CancellationToken token = default)
    {
        if (token.IsCancellationRequested)
            return new AutomationActionResult(AutomationStatus.Cancelled, "Clipboard copy was cancelled; slot unchanged.", Sent: false);

        if (!_backend.TryRead(out var formats, out string readError))
        {
            return new AutomationActionResult(AutomationStatus.Failed, readError);
        }

        return StoreReadFormats(slot, formats, source, suppressToast, expectedVersion, token);
    }

    private AutomationActionResult StoreReadFormats(
        int slot,
        Dictionary<string, byte[]> formats,
        ClipboardSlotSource source = ClipboardSlotSource.Manual,
        bool suppressToast = false,
        long expectedVersion = -1,
        CancellationToken token = default)
    {
        long totalBytes = 0;
        foreach (var bytes in formats.Values)
        {
            totalBytes += bytes.LongLength;
        }

        if (totalBytes > SlotLimitBytes)
        {
            return new AutomationActionResult(AutomationStatus.Failed, "Content exceeds the 32 MB slot limit; slot unchanged.");
        }

        DateTime now = _utcNow();
        byte[]? activeFingerprint = source == ClipboardSlotSource.ActiveMode ? ComputeContentFingerprint(formats) : null;
        ClipboardSlotPreview preview;
        lock (_sync)
        {
            if (token.IsCancellationRequested || (expectedVersion >= 0 && _slotVersions[slot - 1] != expectedVersion))
            {
                return new AutomationActionResult(AutomationStatus.Cancelled, "Clipboard copy was superseded or cancelled; slot unchanged.", Sent: false);
            }

            long otherBytes = 0;
            for (int i = 0; i < SlotCount; i++)
            {
                if (i != slot - 1 && _slots[i] != null)
                {
                    otherBytes += _slots[i]!.Bytes;
                }
            }

            if (otherBytes + totalBytes > TotalLimitBytes)
            {
                return new AutomationActionResult(AutomationStatus.Failed, "Total clipboard memory limit (128 MB) exceeded; clear a slot first.");
            }

            preview = CreatePreview(slot, formats, totalBytes);
            var old = _slots[slot - 1];
            _slots[slot - 1] = new SlotData(formats, preview, totalBytes, source, now);
            _slotVersions[slot - 1]++;
            old?.Preview.Thumbnail?.Dispose();
            if (activeFingerprint != null)
            {
                _lastAutoCapturedFingerprint = activeFingerprint;
                _lastAutoCapturedAtUtc = now;
            }
        }

        // Only record AFTER Win32ClipboardBackend.TryRead privacy filtering passed.
        ClipboardHistoryLog? log = _historyLog ?? _historyLogProvider?.Invoke();
        if (_historyEnabled?.Invoke() == true && log != null)
        {
            log.Record(slot, source, formats, preview, _historySaveImages?.Invoke() == true);
        }

        SlotsChanged?.Invoke();
        if (!suppressToast)
            ToastRaised?.Invoke(new ClipboardToastEvent($"Copied · Slot {slot}", true));

        long sizeKb = Math.Max(1, (totalBytes + 1023) / 1024);
        return new AutomationActionResult(AutomationStatus.Verified, $"Slot {slot}: {preview.Kind} saved ({sizeKb} KB).", Sent: true);
    }

    private static ClipboardSlotPreview CreatePreview(int slot, IReadOnlyDictionary<string, byte[]> formats, long bytes)
    {
        bool hasImage = formats.ContainsKey(Win32ClipboardBackend.FormatPng) ||
                        formats.ContainsKey(Win32ClipboardBackend.FormatDib) ||
                        formats.ContainsKey(Win32ClipboardBackend.FormatDibV5);

        bool hasRichText = formats.ContainsKey(Win32ClipboardBackend.FormatHtml) ||
                           formats.ContainsKey(Win32ClipboardBackend.FormatRtf);

        string kind;
        Image? thumbnail = null;

        if (hasImage)
        {
            kind = "image";
            thumbnail = CreateThumbnail(formats);
        }
        else if (hasRichText)
        {
            kind = "rich text";
        }
        else if (formats.ContainsKey(Win32ClipboardBackend.FormatFileList) && !formats.ContainsKey(Win32ClipboardBackend.FormatUnicodeText))
        {
            kind = "file list";
        }
        else
        {
            kind = "text";
        }

        string textPreview = "";
        if (formats.TryGetValue(Win32ClipboardBackend.FormatUnicodeText, out var textBytes) && textBytes != null && textBytes.Length > 0)
        {
            try
            {
                string text = Encoding.Unicode.GetString(textBytes).TrimEnd('\0');
                int newlineIdx = text.IndexOfAny(new[] { '\r', '\n' });
                string firstLine = newlineIdx >= 0 ? text[..newlineIdx] : text;
                firstLine = firstLine.Trim();
                if (firstLine.Length > 40)
                {
                    firstLine = firstLine[..40];
                }
                textPreview = firstLine;
            }
            catch
            {
                textPreview = "";
            }
        }
        else if (formats.TryGetValue(Win32ClipboardBackend.FormatFileList, out var dropBytes) && dropBytes != null && dropBytes.Length >= 24)
        {
            try
            {
                int offset = BitConverter.ToInt32(dropBytes, 0);
                bool wide = BitConverter.ToInt32(dropBytes, 16) != 0;
                if (offset >= 20 && offset < dropBytes.Length)
                {
                    string raw = wide
                        ? Encoding.Unicode.GetString(dropBytes, offset, dropBytes.Length - offset)
                        : Encoding.Default.GetString(dropBytes, offset, dropBytes.Length - offset);
                    var items = raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    if (items.Length > 0)
                    {
                        string first = Path.GetFileName(items[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        if (first.Length == 0) first = items[0];
                        textPreview = items.Length > 1 ? $"{first} (+{items.Length - 1})" : first;
                        if (textPreview.Length > 40) textPreview = textPreview[..40];
                    }
                }
            }
            catch
            {
                textPreview = "";
            }
        }

        return new ClipboardSlotPreview(slot, Filled: true, kind, textPreview, thumbnail, bytes);
    }

    private static Image? CreateThumbnail(IReadOnlyDictionary<string, byte[]> formats)
    {
        try
        {
            if (formats.TryGetValue(Win32ClipboardBackend.FormatPng, out var pngBytes) && pngBytes != null && pngBytes.Length > 0)
            {
                using var ms = new MemoryStream(pngBytes);
                using var srcImg = Image.FromStream(ms);
                return ScaleDown(srcImg, 96, 64);
            }

            byte[]? dibBytes = null;
            if (formats.TryGetValue(Win32ClipboardBackend.FormatDib, out var dib) && dib != null && dib.Length >= 40)
            {
                dibBytes = dib;
            }
            else if (formats.TryGetValue(Win32ClipboardBackend.FormatDibV5, out var dibV5) && dibV5 != null && dibV5.Length >= 40)
            {
                dibBytes = dibV5;
            }

            if (dibBytes != null)
            {
                int biSize = BitConverter.ToInt32(dibBytes, 0);
                if (biSize >= 40 && dibBytes.Length >= biSize)
                {
                    ushort biBitCount = BitConverter.ToUInt16(dibBytes, 14);
                    uint biCompression = BitConverter.ToUInt32(dibBytes, 16);
                    uint biClrUsed = BitConverter.ToUInt32(dibBytes, 32);

                    int colorTableSize = 0;
                    if (biBitCount <= 8)
                    {
                        int colors = biClrUsed == 0 ? (1 << biBitCount) : (int)biClrUsed;
                        colorTableSize = colors * 4;
                    }
                    else if (biCompression == 3 && biSize == 40)
                    {
                        colorTableSize = 12;
                    }

                    int bfOffBits = 14 + biSize + colorTableSize;
                    int fileSize = 14 + dibBytes.Length;

                    byte[] bmp = new byte[fileSize];
                    bmp[0] = 0x42; // 'B'
                    bmp[1] = 0x4D; // 'M'
                    BitConverter.GetBytes(fileSize).CopyTo(bmp, 2);
                    // bfReserved1 & bfReserved2 = 0
                    BitConverter.GetBytes(bfOffBits).CopyTo(bmp, 10);
                    Buffer.BlockCopy(dibBytes, 0, bmp, 14, dibBytes.Length);

                    using var ms = new MemoryStream(bmp);
                    using var srcImg = Image.FromStream(ms);
                    return ScaleDown(srcImg, 96, 64);
                }
            }
        }
        catch
        {
            // Önizleme oluşturulamazsa görsel bilgisi korunur, thumbnail null bırakılır
        }

        return null;
    }

    private static Image ScaleDown(Image src, int maxW, int maxH)
    {
        if (src.Width <= 0 || src.Height <= 0)
        {
            return new Bitmap(1, 1);
        }

        double scale = Math.Min(1.0, Math.Min((double)maxW / src.Width, (double)maxH / src.Height));
        int targetW = (int)Math.Round(src.Width * scale);
        int targetH = (int)Math.Round(src.Height * scale);
        if (targetW < 1) targetW = 1;
        if (targetH < 1) targetH = 1;

        var thumb = new Bitmap(targetW, targetH);
        using var g = Graphics.FromImage(thumb);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(src, 0, 0, targetW, targetH);
        return thumb;
    }
}
