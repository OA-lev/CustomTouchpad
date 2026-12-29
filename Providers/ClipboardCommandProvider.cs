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

internal sealed class ClipboardCommandProvider : ISystemCommandProvider
{
    private readonly ClipboardSlotService _service;

    private static readonly SystemCommandParam SlotParam = new(
        "slot",
        "Slot (1–6)",
        "int",
        Required: true,
        Min: 1,
        Max: ClipboardSlotService.SlotCount);

    private static readonly SystemCommandParam ModeParam = new(
        "mode",
        "Mode",
        "choice",
        Required: true,
        Choices: new[] { "toggle", "copy", "paste", "delete" });

    private static readonly SystemCommandParam ContentKindParam = new(
        "contentKind",
        "Content type",
        "choice",
        Required: false,
        Choices: new[] { "Metin / Değişken", "Görsel dosyası (PNG/JPG)", "Dosya / Klasör" });

    private static readonly SystemCommandParam TextParam = new(
        "text",
        "Text, variable, or file path",
        "text",
        Required: true);

    private static readonly SystemCommandInfo[] CommandList = new SystemCommandInfo[]
    {
        new(
            "clipboard.openLayer",
            "Multi-Clipboard (1–6)",
            "Toggle / Open Multi-Clipboard Mode",
            "Toggles the persistent green Clipboard Mode overlay (or opens a legacy copy, paste, or delete layer).",
            new[] { ModeParam }),

        new(
            "clipboard.slotSetText",
            "Multi-Clipboard (1–6)",
            "Save text, image, or file to slot",
            "Saves text, a {{variable}}, an image file (PNG/JPG), or a file/folder path into slot 1–6.",
            new[] { SlotParam, ContentKindParam, TextParam }),

        new(
            "clipboard.slotCopy",
            "Multi-Clipboard (1–6)",
            "Copy selection to slot",
            "Sends Ctrl+C in the active app and saves the copied content into the selected slot.",
            new[] { SlotParam }),

        new(
            "clipboard.slotPaste",
            "Multi-Clipboard (1–6)",
            "Paste from slot",
            "Pastes the selected slot's content into the active window with Ctrl+V.",
            new[] { SlotParam }),

        new(
            "clipboard.slotCaptureCurrent",
            "Multi-Clipboard (1–6)",
            "Save Windows Clipboard to slot",
            "Backs up the current Windows Clipboard content into slot 1–6.",
            new[] { SlotParam }),

        new(
            "clipboard.slotLoad",
            "Multi-Clipboard (1–6)",
            "Load slot into Windows Clipboard",
            "Loads the selected slot into the Windows Clipboard without pasting.",
            new[] { SlotParam }),

        new(
            "clipboard.slotClear",
            "Multi-Clipboard (1–6)",
            "Clear slot",
            "Clears the selected Multi-Clipboard slot.",
            new[] { SlotParam }),

        new(
            "clipboard.clearAll",
            "Multi-Clipboard (1–6)",
            "Clear all slots",
            "Clears all Multi-Clipboard slots (1–6).",
            Array.Empty<SystemCommandParam>())
    };

    public IReadOnlyList<SystemCommandInfo> Commands => CommandList;

    public ClipboardCommandProvider(ClipboardSlotService? service = null)
    {
        _service = service ?? ClipboardEngine.Service;
    }

    public async Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(call);
        token.ThrowIfCancellationRequested();

        try
        {
            switch (call.Id)
            {
                case "clipboard.openLayer":
                {
                    string modeStr = GetArg(call, "mode");
                    ClipboardLayerMode mode = modeStr.ToLowerInvariant() switch
                    {
                        "" or "toggle" or "active" => ClipboardLayerMode.Active,
                        "copy" => ClipboardLayerMode.Copy,
                        "paste" => ClipboardLayerMode.Paste,
                        "delete" => ClipboardLayerMode.Delete,
                        _ => ClipboardLayerMode.None
                    };

                    if (mode == ClipboardLayerMode.None)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, $"Invalid clipboard layer mode: '{modeStr}'.");
                    }

                    var openLayer = ClipboardEngine.OpenLayer;
                    if (openLayer == null)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Clipboard layer is not ready.");
                    }

                    bool ok = openLayer(mode);
                    if (ok)
                    {
                        return new AutomationActionResult(AutomationStatus.Verified, "Clipboard layer opened.", Sent: true);
                    }
                    return new AutomationActionResult(AutomationStatus.Failed, "Could not open clipboard layer.");
                }

                case "clipboard.slotSetText":
                {
                    if (!TryGetSlot(call, out int slot, out var err)) return err;
                    string text = call.Args.GetValueOrDefault("text", "");
                    string contentKind = GetArg(call, "contentKind");
                    if (contentKind.StartsWith("Görsel", StringComparison.OrdinalIgnoreCase))
                        return _service.SetImageFromFile(slot, text);
                    if (contentKind.StartsWith("Dosya", StringComparison.OrdinalIgnoreCase))
                        return _service.SetFileDrop(slot, text);
                    return _service.SetText(slot, text);
                }

                case "clipboard.slotCopy":
                {
                    if (!TryGetSlot(call, out int slot, out var err)) return err;
                    MacroClipboardStashContext.BeforeOwnWrite(_service.Backend);
                    try { return await _service.CopySelectionAsync(slot, token).ConfigureAwait(false); }
                    finally { MacroClipboardStashContext.AfterOwnWrite(_service.Backend); }
                }

                case "clipboard.slotCaptureCurrent":
                {
                    if (!TryGetSlot(call, out int slot, out var err)) return err;
                    return _service.CaptureCurrent(slot);
                }

                case "clipboard.slotPaste":
                {
                    if (!TryGetSlot(call, out int slot, out var err)) return err;
                    IntPtr fg = _service.Backend.ForegroundWindow;
                    MacroClipboardStashContext.BeforeOwnWrite(_service.Backend);
                    try { return await _service.PasteAsync(slot, fg, token).ConfigureAwait(false); }
                    finally { MacroClipboardStashContext.AfterOwnWrite(_service.Backend); }
                }

                case "clipboard.slotLoad":
                {
                    if (!TryGetSlot(call, out int slot, out var err)) return err;
                    MacroClipboardStashContext.BeforeOwnWrite(_service.Backend);
                    try { return _service.Load(slot); }
                    finally { MacroClipboardStashContext.AfterOwnWrite(_service.Backend); }
                }

                case "clipboard.slotClear":
                {
                    if (!TryGetSlot(call, out int slot, out var err)) return err;
                    return _service.Clear(slot);
                }

                case "clipboard.clearAll":
                {
                    return _service.ClearAll();
                }

                default:
                    return new AutomationActionResult(AutomationStatus.Unsupported, $"Unknown clipboard command: '{call.Id}'.");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Failed, "Command error: " + ex.Message);
        }
    }

    private static string GetArg(SystemCommandCall call, string name)
    {
        if (call.Args != null && call.Args.TryGetValue(name, out string? val) && val != null)
        {
            return val.Trim();
        }
        return string.Empty;
    }

    private static bool TryGetSlot(SystemCommandCall call, out int slot, out AutomationActionResult error)
    {
        slot = 0;
        string text = GetArg(call, "slot");
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out slot) ||
            slot < 1 || slot > ClipboardSlotService.SlotCount)
        {
            error = new AutomationActionResult(AutomationStatus.Failed, $"Invalid slot number: '{text}'. Slot must be between 1 and {ClipboardSlotService.SlotCount}.");
            return false;
        }

        error = null!;
        return true;
    }
}
