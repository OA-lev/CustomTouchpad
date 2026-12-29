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

public enum ClipboardLayerMode
{
    None,
    Copy,
    Paste,
    Delete,
    Active
}

public enum ClipboardSlotSource
{
    Manual,
    ActiveMode
}

public sealed record ClipboardSlotPreview(
    int Slot,
    bool Filled,
    string Kind,
    string TextPreview,
    Image? Thumbnail,
    long Bytes);

public interface IClipboardBackend
{
    uint SequenceNumber { get; }
    bool TryRead(out Dictionary<string, byte[]> formats, out string error);
    bool TryWrite(IReadOnlyDictionary<string, byte[]> formats, out string error);
    bool SendCopy();
    bool SendPaste();
    IntPtr ForegroundWindow { get; }
}

internal sealed record ClipboardToastEvent(string Text, bool IsSuccess);

internal static class ClipboardEngine
{
    private static readonly Lazy<ClipboardSlotService> LazyService = new(() =>
        new ClipboardSlotService(
            new Win32ClipboardBackend(),
            historyEnabled: () => AyarlarYoneticisi.AktifAyarlar.pano_gecmis_log,
            historySaveImages: () => AyarlarYoneticisi.AktifAyarlar.pano_gecmis_gorsel_kaydet,
            historyLogProvider: () => ClipboardHistoryLog.Default));

    public static ClipboardSlotService Service => LazyService.Value;

    public static Func<ClipboardLayerMode, bool>? OpenLayer { get; set; }
}
