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
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

internal sealed partial class ClipboardSlotService
{
    public const int SlotCount = 6;
    public const long SlotLimitBytes = 32L << 20;   // 32 MB
    public const long TotalLimitBytes = 128L << 20; // 128 MB

    private readonly IClipboardBackend _backend;
    private readonly int _copyTimeoutMs;
    private readonly Func<DateTime> _utcNow;
    private readonly ClipboardHistoryLog? _historyLog;
    private readonly Func<ClipboardHistoryLog>? _historyLogProvider;
    private readonly Func<bool>? _historyEnabled;
    private readonly Func<bool>? _historySaveImages;
    private readonly object _sync = new();
    private readonly SlotData?[] _slots = new SlotData?[SlotCount];
    private readonly long[] _slotVersions = new long[SlotCount];
    private uint? _lastOwnWriteSequence;
    private uint? _lastAutoCapturedSequence;
    private byte[]? _lastAutoCapturedFingerprint;
    private DateTime _lastAutoCapturedAtUtc;
    private byte[]? _lastOwnWriteFingerprint;
    private DateTime _lastOwnWriteAtUtc;
    private int _copyInProgress;

    public event Action? SlotsChanged;
    public event Action<ClipboardToastEvent>? ToastRaised;

    public IClipboardBackend Backend => _backend;

    public ClipboardSlotService(
        IClipboardBackend backend,
        int copyTimeoutMs = 1500,
        Func<DateTime>? utcNow = null,
        ClipboardHistoryLog? historyLog = null,
        Func<bool>? historyEnabled = null,
        Func<bool>? historySaveImages = null,
        Func<ClipboardHistoryLog>? historyLogProvider = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _copyTimeoutMs = copyTimeoutMs > 0 ? copyTimeoutMs : 1500;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _historyLog = historyLog;
        _historyLogProvider = historyLogProvider;
        _historyEnabled = historyEnabled;
        _historySaveImages = historySaveImages;
    }

    public ClipboardSlotSource? GetSlotSource(int slot)
    {
        ValidateSlot(slot);
        lock (_sync)
        {
            return _slots[slot - 1]?.Source;
        }
    }

    public DateTime? GetSlotStoredAtUtc(int slot)
    {
        ValidateSlot(slot);
        lock (_sync)
        {
            return _slots[slot - 1]?.StoredAtUtc;
        }
    }

    public int ClearBySource(ClipboardSlotSource source)
    {
        int cleared = 0;
        lock (_sync)
        {
            for (int i = 0; i < SlotCount; i++)
            {
                var data = _slots[i];
                if (data != null && data.Source == source)
                {
                    data.Preview.Thumbnail?.Dispose();
                    _slots[i] = null;
                    _slotVersions[i]++;
                    cleared++;
                }
            }
            if (cleared > 0)
                _lastAutoCapturedFingerprint = null;
        }
        if (cleared > 0)
            SlotsChanged?.Invoke();
        return cleared;
    }

    public int PurgeExpired(TimeSpan ttl)
    {
        if (ttl <= TimeSpan.Zero) return 0;
        DateTime now = _utcNow();
        int cleared = 0;
        lock (_sync)
        {
            for (int i = 0; i < SlotCount; i++)
            {
                var data = _slots[i];
                if (data != null && data.Source == ClipboardSlotSource.ActiveMode && now - data.StoredAtUtc >= ttl)
                {
                    data.Preview.Thumbnail?.Dispose();
                    _slots[i] = null;
                    _slotVersions[i]++;
                    cleared++;
                }
            }
            if (cleared > 0)
                _lastAutoCapturedFingerprint = null;
        }
        if (cleared > 0)
            SlotsChanged?.Invoke();
        return cleared;
    }

    public int FindSlotForAutoCapture()
    {
        lock (_sync)
        {
            for (int i = 0; i < SlotCount; i++)
            {
                if (_slots[i] == null)
                    return i + 1;
            }
            int oldestSlot = 0;
            DateTime oldestTime = DateTime.MaxValue;
            for (int i = 0; i < SlotCount; i++)
            {
                var data = _slots[i];
                if (data != null && data.Source == ClipboardSlotSource.ActiveMode && data.StoredAtUtc < oldestTime)
                {
                    oldestTime = data.StoredAtUtc;
                    oldestSlot = i + 1;
                }
            }
            return oldestSlot;
        }
    }

    public bool CaptureAutoIfExternal(out int capturedSlot)
    {
        capturedSlot = 0;
        uint seq = _backend.SequenceNumber;
        lock (_sync)
        {
            if (_copyInProgress > 0
                || (_lastOwnWriteSequence.HasValue && _lastOwnWriteSequence.Value == seq)
                || (_lastAutoCapturedSequence.HasValue && _lastAutoCapturedSequence.Value == seq))
            {
                return false;
            }
        }

        if (!_backend.TryRead(out var formats, out _))
            return false;

        byte[] fingerprint = ComputeContentFingerprint(formats);
        DateTime now = _utcNow();
        lock (_sync)
        {
            if (_copyInProgress > 0
                || (_lastOwnWriteSequence.HasValue && _lastOwnWriteSequence.Value == seq)
                || (_lastAutoCapturedSequence.HasValue && _lastAutoCapturedSequence.Value == seq))
            {
                return false;
            }

            if (FingerprintsEqual(fingerprint, _lastAutoCapturedFingerprint))
            {
                _lastAutoCapturedSequence = seq;
                return false;
            }

            if (FingerprintsEqual(fingerprint, _lastOwnWriteFingerprint)
                && (now - _lastOwnWriteAtUtc) <= TimeSpan.FromSeconds(3))
            {
                _lastOwnWriteSequence = seq;
                return false;
            }
        }

        int slot = FindSlotForAutoCapture();
        if (slot == 0) return false;

        var res = StoreReadFormats(slot, formats, ClipboardSlotSource.ActiveMode, suppressToast: true);
        if (res.Status != AutomationStatus.Verified)
            return false;

        lock (_sync)
        {
            _lastAutoCapturedSequence = seq;
            _lastAutoCapturedFingerprint = fingerprint;
            _lastAutoCapturedAtUtc = now;
        }
        capturedSlot = slot;
        return true;
    }

    public bool IsFilled(int slot)
    {
        ValidateSlot(slot);
        lock (_sync)
        {
            return _slots[slot - 1] != null;
        }
    }

    public ClipboardSlotPreview Preview(int slot)
    {
        ValidateSlot(slot);
        lock (_sync)
        {
            var data = _slots[slot - 1];
            if (data == null)
            {
                return new ClipboardSlotPreview(slot, Filled: false, Kind: "empty", TextPreview: "", Thumbnail: null, Bytes: 0L);
            }
            return data.Preview;
        }
    }

    public ClipboardSlotPreview CapturePreviewForPaint(int slot)
    {
        ValidateSlot(slot);
        lock (_sync)
        {
            var data = _slots[slot - 1];
            if (data == null)
            {
                return new ClipboardSlotPreview(slot, Filled: false, Kind: "empty", TextPreview: "", Thumbnail: null, Bytes: 0L);
            }
            Image? cloned = null;
            if (data.Preview.Thumbnail != null)
            {
                try { cloned = (Image)data.Preview.Thumbnail.Clone(); }
                catch { cloned = null; }
            }
            return data.Preview with { Thumbnail = cloned };
        }
    }

    public async Task<AutomationActionResult> CopySelectionAsync(int slot, CancellationToken token, ClipboardSlotSource source = ClipboardSlotSource.Manual)
    {
        ValidateSlot(slot);

        long expectedVersion;
        lock (_sync)
        {
            _copyInProgress++;
            expectedVersion = _slotVersions[slot - 1];
        }
        try
        {
            uint seq0 = _backend.SequenceNumber;
            if (!_backend.SendCopy())
            {
                return new AutomationActionResult(AutomationStatus.Failed, "Could not send copy shortcut (an elevated window may be in front).", Sent: false);
            }

            var sw = Stopwatch.StartNew();
            bool changed = false;
            while (sw.ElapsedMilliseconds < _copyTimeoutMs)
            {
                token.ThrowIfCancellationRequested();
                if (_backend.SequenceNumber != seq0)
                {
                    changed = true;
                    break;
                }
                await Task.Delay(20, token).ConfigureAwait(false);
            }

            if (!changed && _backend.SequenceNumber != seq0)
            {
                changed = true;
            }

            if (!changed)
            {
                ToastRaised?.Invoke(new ClipboardToastEvent("Copy failed", false));
                return new AutomationActionResult(AutomationStatus.Failed, "Nothing was copied; slot unchanged.", Sent: true);
            }

            await Task.Delay(30, token).ConfigureAwait(false);
            var stored = StoreFromClipboard(slot, source, suppressToast: false, expectedVersion: expectedVersion, token: token);
            if (stored.Status == AutomationStatus.Verified)
            {
                lock (_sync)
                {
                    _lastAutoCapturedSequence = _backend.SequenceNumber;
                }
            }
            return stored;
        }
        finally
        {
            lock (_sync) { _copyInProgress--; }
        }
    }

    public AutomationActionResult CaptureCurrent(int slot, ClipboardSlotSource source = ClipboardSlotSource.Manual)
    {
        ValidateSlot(slot);
        return StoreFromClipboard(slot, source);
    }

    public async Task<AutomationActionResult> PasteAsync(int slot, IntPtr expectedForeground, CancellationToken token)
    {
        ValidateSlot(slot);
        token.ThrowIfCancellationRequested();

        Dictionary<string, byte[]> formats;
        lock (_sync)
        {
            var data = _slots[slot - 1];
            if (data == null)
            {
                ToastRaised?.Invoke(new ClipboardToastEvent($"Slot {slot} is empty", false));
                return new AutomationActionResult(AutomationStatus.Failed, $"Slot {slot} is empty.");
            }
            formats = data.Formats;
        }

        if (expectedForeground != IntPtr.Zero && _backend.ForegroundWindow != expectedForeground)
        {
            return new AutomationActionResult(AutomationStatus.Failed, "Target window changed; paste aborted without modifying the clipboard.", Sent: false);
        }

        if (!_backend.TryWrite(formats, out string writeError))
        {
            return new AutomationActionResult(AutomationStatus.Failed, writeError);
        }
        byte[] ownWriteFp = ComputeContentFingerprint(formats);
        lock (_sync)
        {
            _lastOwnWriteSequence = _backend.SequenceNumber;
            _lastOwnWriteFingerprint = ownWriteFp;
            _lastOwnWriteAtUtc = _utcNow();
        }

        if (expectedForeground != IntPtr.Zero && _backend.ForegroundWindow != expectedForeground)
        {
            return new AutomationActionResult(AutomationStatus.Failed, "Target window changed; content loaded to clipboard without sending Ctrl+V.", Sent: false);
        }

        if (!_backend.SendPaste())
        {
            return new AutomationActionResult(AutomationStatus.Failed, "Could not send paste shortcut; content is on the clipboard for manual paste.", Sent: false);
        }

        ToastRaised?.Invoke(new ClipboardToastEvent($"Pasted · Slot {slot}", true));
        return new AutomationActionResult(AutomationStatus.Dispatched, $"Pasted slot {slot}.", Sent: true);
    }

    public AutomationActionResult Load(int slot)
    {
        ValidateSlot(slot);

        Dictionary<string, byte[]> formats;
        lock (_sync)
        {
            var data = _slots[slot - 1];
            if (data == null)
            {
                ToastRaised?.Invoke(new ClipboardToastEvent($"Slot {slot} is empty", false));
                return new AutomationActionResult(AutomationStatus.Failed, $"Slot {slot} is empty.");
            }
            formats = data.Formats;
        }

        if (!_backend.TryWrite(formats, out string error))
        {
            return new AutomationActionResult(AutomationStatus.Failed, error);
        }
        byte[] ownLoadFp = ComputeContentFingerprint(formats);
        lock (_sync)
        {
            _lastOwnWriteSequence = _backend.SequenceNumber;
            _lastOwnWriteFingerprint = ownLoadFp;
            _lastOwnWriteAtUtc = _utcNow();
        }

        ToastRaised?.Invoke(new ClipboardToastEvent($"Loaded to clipboard · Slot {slot}", true));
        return new AutomationActionResult(AutomationStatus.Verified, $"Loaded slot {slot} to clipboard.", Sent: true);
    }

    public AutomationActionResult Clear(int slot)
    {
        ValidateSlot(slot);

        lock (_sync)
        {
            var old = _slots[slot - 1];
            if (old != null)
            {
                old.Preview.Thumbnail?.Dispose();
                _slots[slot - 1] = null;
            }
            _slotVersions[slot - 1]++;
            _lastAutoCapturedFingerprint = null;
        }

        SlotsChanged?.Invoke();
        ToastRaised?.Invoke(new ClipboardToastEvent($"Cleared · Slot {slot}", true));
        return new AutomationActionResult(AutomationStatus.Verified, $"Cleared slot {slot}.", Sent: true);
    }

    public AutomationActionResult ClearAll()
    {
        lock (_sync)
        {
            for (int i = 0; i < SlotCount; i++)
            {
                var old = _slots[i];
                if (old != null)
                {
                    old.Preview.Thumbnail?.Dispose();
                    _slots[i] = null;
                }
                _slotVersions[i]++;
            }
            _lastAutoCapturedFingerprint = null;
        }

        SlotsChanged?.Invoke();
        ToastRaised?.Invoke(new ClipboardToastEvent("All slots cleared", true));
        return new AutomationActionResult(AutomationStatus.Verified, "All slots cleared.", Sent: true);
    }

    public AutomationActionResult CaptureFromSystemClipboard(int slot, ClipboardSlotSource source = ClipboardSlotSource.Manual)
    {
        ValidateSlot(slot);
        return StoreFromClipboard(slot, source);
    }

    public AutomationActionResult SetText(int slot, string text, ClipboardSlotSource source = ClipboardSlotSource.Manual)
    {
        ValidateSlot(slot);
        if (string.IsNullOrEmpty(text))
        {
            return Clear(slot);
        }

        byte[] utf16 = Encoding.Unicode.GetBytes(text + "\0");
        var formats = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [Win32ClipboardBackend.FormatUnicodeText] = utf16
        };
        return StoreFormats(slot, formats, $"Saved · Slot {slot}", $"Saved to slot {slot}.", source);
    }

    public AutomationActionResult SetImageFromFile(int slot, string imagePath)
    {
        ValidateSlot(slot);
        string cleaned = (imagePath ?? "").Trim().Trim('"');
        if (cleaned.Length == 0 || !File.Exists(cleaned))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"Image file not found: '{cleaned}'.");
        }

        var fileInfo = new FileInfo(cleaned);
        if (fileInfo.Length <= 0 || fileInfo.Length > SlotLimitBytes)
        {
            return new AutomationActionResult(AutomationStatus.Failed, "Image file is empty or exceeds the 32 MB slot limit; slot unchanged.");
        }

        byte[] pngBytes;
        byte[]? dibBytes = null;
        try
        {
            using var img = Image.FromFile(cleaned);
            using var ms = new MemoryStream();
            img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            pngBytes = ms.ToArray();

            using var rgb = new Bitmap(img.Width, img.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(rgb))
            {
                g.Clear(Color.White);
                g.DrawImage(img, 0, 0, img.Width, img.Height);
            }
            using var bmpMs = new MemoryStream();
            rgb.Save(bmpMs, System.Drawing.Imaging.ImageFormat.Bmp);
            if (bmpMs.Length > 54)
            {
                byte[] bmpBytes = bmpMs.ToArray();
                dibBytes = bmpBytes[14..];
            }
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Failed, "Could not read image: " + ex.Message);
        }

        var formats = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [Win32ClipboardBackend.FormatPng] = pngBytes
        };
        if (dibBytes != null && pngBytes.LongLength + dibBytes.LongLength <= SlotLimitBytes)
        {
            formats[Win32ClipboardBackend.FormatDib] = dibBytes;
        }
        string label = Path.GetFileName(cleaned);
        return StoreFormats(slot, formats, $"Image saved · Slot {slot}", $"Slot {slot}: image saved ({label}).");
    }

    public AutomationActionResult SetFileDrop(int slot, string fileOrFolderPath)
    {
        ValidateSlot(slot);
        string cleaned = (fileOrFolderPath ?? "").Trim().Trim('"');
        if (cleaned.Length == 0 || (!File.Exists(cleaned) && !Directory.Exists(cleaned)))
        {
            return new AutomationActionResult(AutomationStatus.Failed, $"File or folder not found: '{cleaned}'.");
        }

        string fullPath = Path.GetFullPath(cleaned);
        byte[] pathBytes = Encoding.Unicode.GetBytes(fullPath + "\0\0");
        // Win32 DROPFILES struct: pFiles(4) + pt.x(4) + pt.y(4) + fNC(4) + fWide(4) = 20 bytes
        byte[] dropFiles = new byte[20 + pathBytes.Length];
        BitConverter.GetBytes(20).CopyTo(dropFiles, 0);
        BitConverter.GetBytes(1).CopyTo(dropFiles, 16); // fWide = TRUE (UTF-16LE)
        Buffer.BlockCopy(pathBytes, 0, dropFiles, 20, pathBytes.Length);

        var formats = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [Win32ClipboardBackend.FormatFileList] = dropFiles
        };
        string label = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (label.Length == 0) label = fullPath;
        return StoreFormats(slot, formats, $"File saved · Slot {slot}", $"Slot {slot}: file/folder saved ({label}).");
    }

    private AutomationActionResult StoreFormats(
        int slot,
        Dictionary<string, byte[]> formats,
        string toastText,
        string message,
        ClipboardSlotSource source = ClipboardSlotSource.Manual)
    {
        long totalBytes = 0;
        foreach (var bytes in formats.Values)
            totalBytes += bytes.LongLength;

        if (totalBytes > SlotLimitBytes)
        {
            return new AutomationActionResult(AutomationStatus.Failed, "Content exceeds the 32 MB slot limit; slot unchanged.");
        }

        ClipboardSlotPreview preview;
        lock (_sync)
        {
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
            _slots[slot - 1] = new SlotData(formats, preview, totalBytes, source, _utcNow());
            _slotVersions[slot - 1]++;
            old?.Preview.Thumbnail?.Dispose();
        }

        SlotsChanged?.Invoke();
        ToastRaised?.Invoke(new ClipboardToastEvent(toastText, true));
        return new AutomationActionResult(AutomationStatus.Verified, message, Sent: true);
    }

    public string GetFullText(int slot)
    {
        ValidateSlot(slot);
        lock (_sync)
        {
            var data = _slots[slot - 1];
            if (data == null || !data.Formats.TryGetValue(Win32ClipboardBackend.FormatUnicodeText, out var bytes) || bytes == null || bytes.Length == 0)
            {
                return "";
            }
            try
            {
                return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
            }
            catch
            {
                return "";
            }
        }
    }

    private static byte[] ComputeContentFingerprint(IReadOnlyDictionary<string, byte[]> formats)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        static void FeedTag(IncrementalHash h, string tag)
        {
            byte[] b = Encoding.UTF8.GetBytes(tag);
            h.AppendData(b);
        }

        if (formats.TryGetValue(Win32ClipboardBackend.FormatFileList, out var fileBytes) && fileBytes is { Length: > 0 })
        {
            FeedTag(sha, "FILES:");
            sha.AppendData(fileBytes);
        }
        else if (formats.TryGetValue(Win32ClipboardBackend.FormatUnicodeText, out var textBytes) && textBytes is { Length: > 0 })
        {
            FeedTag(sha, "TEXT:");
            string normalized = Encoding.Unicode.GetString(textBytes).TrimEnd('\0');
            sha.AppendData(Encoding.UTF8.GetBytes(normalized));
        }
        else if (formats.TryGetValue(Win32ClipboardBackend.FormatPng, out var pngBytes) && pngBytes is { Length: > 0 })
        {
            FeedTag(sha, "PNG:");
            sha.AppendData(pngBytes);
        }
        else if (formats.TryGetValue(Win32ClipboardBackend.FormatDib, out var dibBytes) && dibBytes is { Length: > 0 })
        {
            FeedTag(sha, "DIB:");
            sha.AppendData(dibBytes);
        }
        else if (formats.TryGetValue(Win32ClipboardBackend.FormatDibV5, out var dibV5Bytes) && dibV5Bytes is { Length: > 0 })
        {
            FeedTag(sha, "DIBV5:");
            sha.AppendData(dibV5Bytes);
        }
        else
        {
            foreach (var key in formats.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                FeedTag(sha, key.ToUpperInvariant());
                var data = formats[key] ?? Array.Empty<byte>();
                sha.AppendData(BitConverter.GetBytes(data.Length));
                sha.AppendData(data);
            }
        }

        return sha.GetHashAndReset();
    }

    private static bool FingerprintsEqual(byte[]? a, byte[]? b)
        => a != null && b != null && a.AsSpan().SequenceEqual(b);

    private static void ValidateSlot(int slot)
    {
        if (slot < 1 || slot > SlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(slot), $"Slot number must be between 1 and {SlotCount} (got: {slot}).");
        }
    }

    private sealed record SlotData(
        Dictionary<string, byte[]> Formats,
        ClipboardSlotPreview Preview,
        long Bytes,
        ClipboardSlotSource Source,
        DateTime StoredAtUtc);
}
