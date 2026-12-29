using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

internal static class ClipboardVerification
{
    private static int _failures;
    private static int _total;

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void Case(string name, Action test)
    {
        _total++;
        try
        {
            test();
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine("FAIL " + name + ": " + ex.Message);
        }
    }

    public static int Run()
    {
        _failures = 0;
        _total = 0;

        Case("copy_selection_fills_slot_and_verified", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Deneme metni\0");
            var service = new ClipboardSlotService(backend);

            var result = service.CopySelectionAsync(1, CancellationToken.None).GetAwaiter().GetResult();
            Check(result.Status == AutomationStatus.Verified, "Durum Verified olmalı.");
            Check(result.Sent, "Sent true olmalı.");
            Check(service.IsFilled(1), "Yuva 1 dolu olmalı.");
            Check(service.Preview(1).TextPreview == "Deneme metni", "Önizleme ilk satırı eşleşmeli.");
        });

        Case("copy_selection_unchanged_sequence_fails_and_preserves_slot", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Eski içerik\0");
            var service = new ClipboardSlotService(backend, copyTimeoutMs: 60);

            var initResult = service.CaptureCurrent(1);
            Check(initResult.Status == AutomationStatus.Verified, "Başlangıç içeriği alınamadı.");
            Check(service.Preview(1).TextPreview == "Eski içerik", "Eski içerik önizlemede görünmeli.");

            backend.AutoIncrementSequenceOnCopy = false;
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Yeni içerik\0");

            var result = service.CopySelectionAsync(1, CancellationToken.None).GetAwaiter().GetResult();
            Check(result.Status == AutomationStatus.Failed, "Sıra numarası değişmeyince Failed olmalı.");
            Check(result.Sent, "Kısayol gönderildiği için Sent true olmalı.");
            Check(service.Preview(1).TextPreview == "Eski içerik", "Eski yuva içeriği korunmalı.");
        });

        Case("privacy_marked_content_rejected", () =>
        {
            var backend = new FakeClipboardBackend { IsPrivate = true };
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Gizli sifre\0");
            var service = new ClipboardSlotService(backend);

            var result = service.CaptureCurrent(2);
            Check(result.Status == AutomationStatus.Failed, "Gizli içerik Failed olmalı.");
            Check(result.Message.Contains("gizli"), "Hata mesajı gizlilik uyarısı içermeli.");
            Check(!service.IsFilled(2), "Yuva 2 dolmamalı.");
        });

        Case("slot_limit_32mb_rejected", () =>
        {
            var backend = new FakeClipboardBackend();
            byte[] oversized = new byte[33L * 1024 * 1024]; // 33 MB
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = oversized;
            var service = new ClipboardSlotService(backend);

            var result = service.CaptureCurrent(3);
            Check(result.Status == AutomationStatus.Failed, "33 MB içerik reddedilmeli.");
            Check(result.Message.Contains("32 MB"), "Hata mesajında 32 MB sınırı yer almalı.");
            Check(!service.IsFilled(3), "Yuva 3 dolmamalı.");
        });

        Case("total_limit_128mb_rejected", () =>
        {
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);

            byte[] chunk25Mb = new byte[25L * 1024 * 1024]; // 25 MB
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = chunk25Mb;

            for (int i = 1; i <= 5; i++)
            {
                var r = service.CaptureCurrent(i);
                Check(r.Status == AutomationStatus.Verified, $"Yuva {i} yüklenemedi.");
            }

            byte[] chunk10Mb = new byte[10L * 1024 * 1024]; // 10 MB (125 + 10 = 135 MB > 128 MB)
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = chunk10Mb;

            var result = service.CaptureCurrent(6);
            Check(result.Status == AutomationStatus.Failed, "Toplam sınır aşıldığında Failed olmalı.");
            Check(result.Message.Contains("128 MB"), "Hata mesajında 128 MB sınırı yer almalı.");
            Check(!service.IsFilled(6), "Yuva 6 dolmamalı.");
        });

        Case("paste_writes_to_clipboard_sends_paste_once_and_dispatched", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Yapistirilacak metin\0");
            var service = new ClipboardSlotService(backend);
            service.CaptureCurrent(1);

            backend.Formats.Clear();
            backend.SendPasteCount = 0;

            var result = service.PasteAsync(1, backend.ForegroundWindow, CancellationToken.None).GetAwaiter().GetResult();
            Check(result.Status == AutomationStatus.Dispatched, "Durum Dispatched olmalı.");
            Check(result.Sent, "Sent true olmalı.");
            Check(backend.SendPasteCount == 1, "SendPaste tam bir kez çağrılmalı.");
            Check(backend.Formats.ContainsKey(Win32ClipboardBackend.FormatUnicodeText), "Pano içeriğine yazılmış olmalı.");
        });

        Case("paste_foreground_window_changed_aborts_shortcut", () =>
        {
            var backend = new FakeClipboardBackend { ForegroundWindow = (IntPtr)0x9999 };
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Metin\0");
            var service = new ClipboardSlotService(backend);
            service.CaptureCurrent(1);

            backend.SendPasteCount = 0;
            var result = service.PasteAsync(1, expectedForeground: (IntPtr)0x1111, CancellationToken.None).GetAwaiter().GetResult();
            Check(result.Status == AutomationStatus.Failed, "Pencere değiştiğinde Failed olmalı.");
            Check(!result.Sent, "Sent false olmalı.");
            Check(backend.SendPasteCount == 0, "SendPaste hiç çağrılmamalı.");
            Check(result.Message.Contains("Target window changed"), "Mesajda hedef pencere uyarısı yer almalı.");
        });

        Case("empty_slot_operations_fail", () =>
        {
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);

            var pasteResult = service.PasteAsync(5, IntPtr.Zero, CancellationToken.None).GetAwaiter().GetResult();
            Check(pasteResult.Status == AutomationStatus.Failed, "Boş yuva yapıştırma Failed olmalı.");
            Check(pasteResult.Message.Contains("empty"), "Mesajda boş yuva bilgisi yer almalı.");

            var loadResult = service.Load(5);
            Check(loadResult.Status == AutomationStatus.Failed, "Boş yuvayı panoya yükleme Failed olmalı.");
            Check(loadResult.Message.Contains("empty"), "Mesajda boş yuva bilgisi yer almalı.");
        });

        Case("clear_and_clear_all", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("test\0");
            var service = new ClipboardSlotService(backend);
            service.CaptureCurrent(1);
            service.CaptureCurrent(2);

            Check(service.IsFilled(1) && service.IsFilled(2), "1 ve 2 dolu olmalı.");

            var clear1 = service.Clear(1);
            Check(clear1.Status == AutomationStatus.Verified, "Clear Verified olmalı.");
            Check(!service.IsFilled(1), "Yuva 1 boşalmış olmalı.");
            Check(service.IsFilled(2), "Yuva 2 hala dolu olmalı.");

            var clearAll = service.ClearAll();
            Check(clearAll.Status == AutomationStatus.Verified, "ClearAll Verified olmalı.");
            Check(!service.IsFilled(2), "Tüm yuvalar boşalmış olmalı.");
        });

        Case("preview_multiline_text_truncates_first_line_and_kind_is_metin", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("merhaba\ndünya\0");
            var service = new ClipboardSlotService(backend);
            service.CaptureCurrent(1);

            var p = service.Preview(1);
            Check(p.Kind == "text", $"Kind 'text' olmalı, gerçek: '{p.Kind}'");
            Check(p.TextPreview == "merhaba", $"TextPreview 'merhaba' olmalı, gerçek: '{p.TextPreview}'");
            Check(p.Thumbnail == null, "Metin için Thumbnail null olmalı.");

            string sixtyChars = new string('A', 60);
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes(sixtyChars + "\0");
            service.CaptureCurrent(2);
            var p2 = service.Preview(2);
            Check(p2.TextPreview.Length == 40, $"TextPreview 40 karakter olmalı, gerçek: {p2.TextPreview.Length}");
        });

        Case("preview_html_format_kind_is_zengin_metin", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatHtml] = Encoding.UTF8.GetBytes("<html><body>test</body></html>");
            var service = new ClipboardSlotService(backend);
            service.CaptureCurrent(1);

            var p = service.Preview(1);
            Check(p.Kind == "rich text", $"Kind 'rich text' olmalı, gerçek: '{p.Kind}'");
            Check(p.Thumbnail == null, "Zengin metin için Thumbnail null olmalı.");
        });

        Case("preview_small_2x2_dib_kind_is_gorsel_and_thumbnail_not_null", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatDib] = Create2x2Dib32();
            var service = new ClipboardSlotService(backend);
            service.CaptureCurrent(1);

            var p = service.Preview(1);
            Check(p.Kind == "image", $"Kind 'image' olmalı, gerçek: '{p.Kind}'");
            Check(p.Thumbnail != null, "Thumbnail null olmamalı.");
            Check(p.Thumbnail!.Width <= 96 && p.Thumbnail.Height <= 64, "Thumbnail boyutları 96x64 sınırını aşmamalı.");
        });

        Case("command_provider_catalog_and_parameters", () =>
        {
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);
            var provider = new ClipboardCommandProvider(service);

            Check(provider.Commands.Count == 8, $"Komut sayısı 8 olmalı, gerçek: {provider.Commands.Count}");
            Check(provider.Commands.Any(c => c.Id == "clipboard.slotSetText"), "clipboard.slotSetText komutu katalogda olmalı.");

            foreach (var cmd in provider.Commands)
            {
                Check(cmd.Id.StartsWith("clipboard."), $"Komut kimliği 'clipboard.' ile başlamalı: {cmd.Id}");
                Check(cmd.Category == "Multi-Clipboard (1–6)", $"Kategori 'Multi-Clipboard (1–6)' olmalı: {cmd.Category}");

                var slotParam = cmd.Params.FirstOrDefault(p => p.Name == "slot");
                if (slotParam != null)
                {
                    Check(slotParam.Kind == "int" && slotParam.Min == 1 && slotParam.Max == 6 && slotParam.Required,
                        $"Yuva parametresi int 1..6 olmalı: {cmd.Id}");
                }
            }
        });

        Case("open_layer_null_fails", () =>
        {
            ClipboardEngine.OpenLayer = null;
            var backend = new FakeClipboardBackend();
            var provider = new ClipboardCommandProvider(new ClipboardSlotService(backend));

            var call = new SystemCommandCall("clipboard.openLayer", new Dictionary<string, string> { ["mode"] = "copy" });
            var res = provider.ExecuteAsync(call, CancellationToken.None).GetAwaiter().GetResult();
            Check(res.Status == AutomationStatus.Failed, "OpenLayer null iken Failed dönmeli.");
            Check(res.Message.Contains("not ready"), "Mesajda 'not ready' uyarısı olmalı.");
        });

        Case("open_layer_assigned_invokes_with_paste_mode", () =>
        {
            ClipboardLayerMode receivedMode = ClipboardLayerMode.None;
            ClipboardEngine.OpenLayer = m =>
            {
                receivedMode = m;
                return true;
            };

            var backend = new FakeClipboardBackend();
            var provider = new ClipboardCommandProvider(new ClipboardSlotService(backend));

            var call = new SystemCommandCall("clipboard.openLayer", new Dictionary<string, string> { ["mode"] = "paste" });
            var res = provider.ExecuteAsync(call, CancellationToken.None).GetAwaiter().GetResult();
            Check(res.Status == AutomationStatus.Verified, "OpenLayer true dönünce Verified olmalı.");
            Check(receivedMode == ClipboardLayerMode.Paste, $"Mod Paste olmalı, gerçek: {receivedMode}");
        });

        Case("slot_set_text_writes_directly_to_slot", () =>
        {
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);
            var provider = new ClipboardCommandProvider(service);

            var call = new SystemCommandCall("clipboard.slotSetText", new Dictionary<string, string> { ["slot"] = "2", ["text"] = "merhaba" });
            var res = provider.ExecuteAsync(call, CancellationToken.None).GetAwaiter().GetResult();
            Check(res.Status == AutomationStatus.Verified, "slotSetText Verified dönmeli.");
            Check(service.IsFilled(2) && service.GetFullText(2) == "merhaba", $"Kutu 2 'merhaba' içermeli, gerçek: {service.GetFullText(2)}");
        });

        Case("layer_copy_to_slot", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Yeni kopyalanan\0");
            int sendCopyCount = 0;
            backend.OnSendCopy = () => sendCopyCount++;
            var service = new ClipboardSlotService(backend);

            IntPtr fg = (IntPtr)1;
            string lastStatus = "";
            var controller = new ClipboardLayerController(service, () => fg, s => lastStatus = s);

            controller.Open(ClipboardLayerMode.Copy, 1000);
            Check(controller.IsOpen, "Açık olmalı.");
            Check(controller.Mode == ClipboardLayerMode.Copy, "Mod Copy olmalı.");

            bool handled = controller.Handle(TriggerRef.Tap(2, 1), 1010);
            Check(handled, "Tap(2,1) handled true dönmeli.");

            controller.LastOperation?.GetAwaiter().GetResult();

            Check(service.IsFilled(2), "Yuva 2 dolu olmalı.");
            Check(sendCopyCount == 1, "SendCopy tam 1 kez çağrılmış olmalı.");
            Check(!controller.IsOpen, "İşlem sonrası katman kapalı olmalı.");
        });

        Case("layer_overwrite_needs_second_tap", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("İlk metin\0");
            int sendCopyCount = 0;
            backend.OnSendCopy = () => sendCopyCount++;
            var service = new ClipboardSlotService(backend);
            service.CaptureCurrent(3);

            IntPtr fg = (IntPtr)1;
            string lastStatus = "";
            var controller = new ClipboardLayerController(service, () => fg, s => lastStatus = s);

            controller.Open(ClipboardLayerMode.Copy, 1000);
            Check(controller.IsOpen, "Katman açık olmalı.");

            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("İkinci metin\0");

            bool h1 = controller.Handle(TriggerRef.Tap(3, 1), 1010);
            Check(h1, "İlk tap handled true olmalı.");
            Check(sendCopyCount == 0, "İlk tap'te SendCopy 0 olmalı.");
            Check(controller.PendingSlot == 3, "PendingSlot 3 olmalı.");
            Check(controller.IsOpen, "Katman hala açık olmalı.");

            bool h2 = controller.Handle(TriggerRef.Tap(3, 1), 1020);
            Check(h2, "İkinci tap handled true olmalı.");
            controller.LastOperation?.GetAwaiter().GetResult();

            Check(sendCopyCount == 1, "İkinci tap'ten sonra SendCopy 1 olmalı.");
            Check(!controller.IsOpen, "Katman kapanmış olmalı.");
            Check(service.Preview(3).TextPreview == "İkinci metin", "Yuva 3 yeni metinle güncellenmiş olmalı.");
        });

        Case("toast_double_paint_preserves_shared_fonts_bug1", () =>
        {
            using var toast = new ClipboardToastForm();
            using var bmp = new System.Drawing.Bitmap(200, 40);
            var onPaint = typeof(ClipboardToastForm).GetMethod("OnPaint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            using var g = System.Drawing.Graphics.FromImage(bmp);
            var args = new System.Windows.Forms.PaintEventArgs(g, new System.Drawing.Rectangle(0, 0, 200, 40));
            onPaint.Invoke(toast, new object[] { args });
            onPaint.Invoke(toast, new object[] { args });
            Check(UiTheme.Small.GetHeight() > 0 && UiTheme.Title.GetHeight() > 0, "Shared UiTheme fonts were disposed during paint.");
        });

        Case("clipboard_stash_context_tracks_own_writes_bug9", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("original\0");
            using var stash = new MacroClipboardStash();
            stash.Save(backend);
            using (MacroClipboardStashContext.Use(stash))
            {
                MacroClipboardStashContext.BeforeOwnWrite(backend);
                backend.TryWrite(new Dictionary<string, byte[]> { [Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("slot1\0") }, out _);
                MacroClipboardStashContext.AfterOwnWrite(backend);
            }
            var res = stash.Restore(backend);
            Check(res.Message == "Clipboard restored.", "Expected restore after own write: " + res.Message);
            Check(backend.TryRead(out var restored, out _) && Encoding.Unicode.GetString(restored[Win32ClipboardBackend.FormatUnicodeText]).TrimEnd('\0') == "original", "Original clipboard text not restored.");
        });

        Case("clipboard_set_image_includes_png_and_dib_bug_r3_1", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ct-clip-dib-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string pngPath = Path.Combine(tempDir, "img.png");
                using (var bmp = new Bitmap(6, 4))
                {
                    bmp.SetPixel(2, 1, Color.DodgerBlue);
                    bmp.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
                }
                var backend = new FakeClipboardBackend();
                var service = new ClipboardSlotService(backend);
                var setRes = service.SetImageFromFile(1, pngPath);
                Check(setRes.Status == AutomationStatus.Verified, "SetImageFromFile failed: " + setRes.Message);
                var loadRes = service.Load(1);
                Check(loadRes.Status == AutomationStatus.Verified, "Load failed: " + loadRes.Message);
                Check(backend.Formats.ContainsKey(Win32ClipboardBackend.FormatPng), "FormatPng missing on load");
                Check(backend.Formats.TryGetValue(Win32ClipboardBackend.FormatDib, out var dib) && dib != null && dib.Length > 40, "FormatDib missing or too short on load");
                int biSize = BitConverter.ToInt32(dib!, 0);
                int biWidth = BitConverter.ToInt32(dib!, 4);
                int biHeight = BitConverter.ToInt32(dib!, 8);
                Check(biSize >= 40 && biWidth == 6 && Math.Abs(biHeight) == 4, $"Unexpected DIB header: size={biSize}, w={biWidth}, h={biHeight}");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

        Case("clipboard_stash_auto_restores_on_abort_and_respects_external_bug_r3_2", () =>
        {
            AutomationStep Cmd(string id, string? output = null, params (string K, string V)[] args)
                => new(WindowsStepKind.SystemCommand, null, new SystemCommandCall(id, args.ToDictionary(x => x.K, x => x.V)).ToJson()) { Output = output };

            string ReadClip(FakeClipboardBackend b) => b.Formats.TryGetValue(Win32ClipboardBackend.FormatUnicodeText, out var bytes)
                ? Encoding.Unicode.GetString(bytes).TrimEnd('\0') : "";

            // 1. flow.stop after clipboard.save + setText("DIRTY")
            var b1 = new FakeClipboardBackend();
            b1.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("SENTINEL_1\0");
            var h1 = new StashTestLocalHost(b1);
            var defStop = new AutomationMacroDefinition
            {
                Id = "r3-2-stop", Name = "Stop", Target = new(AutomationTechnology.System), ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                Steps = new() { Cmd("clipboard.save"), Cmd("clipboard.setText", null, ("text", "DIRTY_STOP")), Cmd("flow.stop", null, ("mesaj", "iptal")) }
            };
            var r1 = AutomationMacroRunner.ExecuteAsync(new SystemAutomationDriver(), defStop, () => true, _ => { }, CancellationToken.None, null, h1).GetAwaiter().GetResult();
            Check(r1.Status == AutomationStatus.Stopped, "Expected Stopped: " + r1.Status);
            Check(ReadClip(b1) == "SENTINEL_1", "Expected auto-restore after flow.stop, got: " + ReadClip(b1));

            // 2. Error (1/0) after clipboard.save + setText("DIRTY")
            var b2 = new FakeClipboardBackend();
            b2.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("SENTINEL_2\0");
            var h2 = new StashTestLocalHost(b2);
            var defErr = new AutomationMacroDefinition
            {
                Id = "r3-2-err", Name = "Err", Target = new(AutomationTechnology.System), ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                Steps = new() { Cmd("clipboard.save"), Cmd("clipboard.setText", null, ("text", "DIRTY_ERR")), Cmd("math.eval", "sonuc", ("expression", "1/0")) }
            };
            var r2 = AutomationMacroRunner.ExecuteAsync(new SystemAutomationDriver(), defErr, () => true, _ => { }, CancellationToken.None, null, h2).GetAwaiter().GetResult();
            Check(r2.Status == AutomationStatus.Failed, "Expected Failed on 1/0: " + r2.Status);
            Check(ReadClip(b2) == "SENTINEL_2", "Expected auto-restore after error, got: " + ReadClip(b2));

            // 3. External clipboard write during run must NOT be overwritten on abort
            var b3 = new FakeClipboardBackend();
            b3.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("SENTINEL_3\0");
            var h3 = new StashTestLocalHost(b3);
            var defExt = new AutomationMacroDefinition
            {
                Id = "r3-2-ext", Name = "Ext", Target = new(AutomationTechnology.System), ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
                Steps = new() { Cmd("clipboard.save"), Cmd("clipboard.setText", null, ("text", "DIRTY_EXT")), Cmd("flow.stop", null, ("mesaj", "iptal")) }
            };
            var r3 = AutomationMacroRunner.ExecuteAsync(new SystemAutomationDriver(), defExt, () => true, msg => {
                if (msg.Contains("2/3")) { b3.TryWrite(new Dictionary<string, byte[]> { [Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("EXTERNAL_USER\0") }, out _); }
            }, CancellationToken.None, null, h3).GetAwaiter().GetResult();
            Check(r3.Status == AutomationStatus.Stopped, "Expected Stopped: " + r3.Status);
            Check(ReadClip(b3) == "EXTERNAL_USER", "External clipboard must NOT be overwritten on abort, got: " + ReadClip(b3));
        });

        Case("layer_paste_and_target_change", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Yapışacak\0");
            var service = new ClipboardSlotService(backend);
            service.CaptureCurrent(1);

            IntPtr fg = (IntPtr)1;
            string lastStatus = "";
            var controller = new ClipboardLayerController(service, () => fg, s => lastStatus = s);

            controller.Open(ClipboardLayerMode.Paste, 1000);
            Check(controller.IsOpen, "Katman açılmış olmalı.");
            Check(controller.Target == (IntPtr)1, "Target 1 olmalı.");

            fg = (IntPtr)2;
            backend.SendPasteCount = 0;

            bool h1 = controller.Handle(TriggerRef.Tap(1, 1), 1010);
            Check(h1, "Tap handled true olmalı.");
            Check(backend.SendPasteCount == 0, "Pencere değiştiği için SendPaste 0 olmalı.");
            Check(!controller.IsOpen, "Pencere değiştiği için katman kapalı olmalı.");

            fg = (IntPtr)1;
            backend.ForegroundWindow = (IntPtr)1;
            controller.Open(ClipboardLayerMode.Paste, 2000);
            Check(controller.IsOpen, "Katman yeniden açılmış olmalı.");

            bool h2 = controller.Handle(TriggerRef.Tap(1, 1), 2010);
            Check(h2, "Tap handled true olmalı.");
            controller.LastOperation?.GetAwaiter().GetResult();

            Check(backend.SendPasteCount == 1, "SendPaste 1 kez çağrılmış olmalı.");
            Check(!controller.IsOpen, "Katman kapalı olmalı.");
        });

        Case("layer_hold_deletes_and_clear_all", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Silinecek\0");
            var service = new ClipboardSlotService(backend);
            service.CaptureCurrent(4);
            service.CaptureCurrent(1);

            IntPtr fg = (IntPtr)1;
            string lastStatus = "";
            var controller = new ClipboardLayerController(service, () => fg, s => lastStatus = s);

            controller.Open(ClipboardLayerMode.Copy, 1000);
            bool hHold = controller.Handle(TriggerRef.Hold(4), 1010);
            Check(hHold, "Hold handled true olmalı.");
            Check(!service.IsFilled(4), "Yuva 4 silinmiş olmalı.");
            Check(!controller.IsOpen, "Katman kapanmış olmalı.");

            controller.Open(ClipboardLayerMode.Delete, 2000);
            Check(controller.IsOpen, "Delete modunda açık olmalı.");

            bool hSwipe1 = controller.Handle(TriggerRef.Swipe(TouchpadEdge.Bottom, SwipeDirection.Right), 2010);
            Check(hSwipe1, "İlk Swipe handled true olmalı.");
            Check(controller.ClearAllPending, "ClearAllPending true olmalı.");
            Check(service.IsFilled(1), "Henüz yuvalar silinmemiş olmalı.");
            Check(controller.IsOpen, "Katman hala açık olmalı.");

            bool hSwipe2 = controller.Handle(TriggerRef.Swipe(TouchpadEdge.Bottom, SwipeDirection.Right), 2660);
            Check(hSwipe2, "İkinci Swipe handled true olmalı.");
            Check(!service.IsFilled(1), "Tüm yuvalar silinmiş olmalı.");
            Check(!controller.IsOpen, "Katman kapanmış olmalı.");
        });

        Case("layer_clear_all_requires_600ms_cooldown", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Test\0");
            var service = new ClipboardSlotService(backend);
            service.CaptureCurrent(1);
            service.CaptureCurrent(2);

            IntPtr fg = (IntPtr)1;
            string lastStatus = "";
            var controller = new ClipboardLayerController(service, () => fg, s => lastStatus = s);

            controller.Open(ClipboardLayerMode.Delete, 1000);
            Check(controller.IsOpen, "Katman açık olmalı.");

            // İlk kaydırma: onay ister (nowMs = 1050)
            bool h1 = controller.Handle(TriggerRef.Swipe(TouchpadEdge.Bottom, SwipeDirection.Right), 1050);
            Check(h1, "İlk swipe işlenmeli.");
            Check(controller.ClearAllPending, "ClearAllPending true olmalı.");
            Check(service.IsFilled(1) && service.IsFilled(2), "Henüz yuvalar silinmemeli.");
            Check(lastStatus.Contains("right again"), "Onay mesajı verilmeli.");

            // 600 ms dolmadan gelen ikinci kaydırma (1050 + 200 = 1250 ms) -> reddedilmeli
            bool hTooSoon = controller.Handle(TriggerRef.Swipe(TouchpadEdge.Bottom, SwipeDirection.Right), 1250);
            Check(hTooSoon, "Erken swipe işlenmeli.");
            Check(controller.ClearAllPending, "ClearAllPending hala true olmalı.");
            Check(service.IsFilled(1) && service.IsFilled(2), "600 ms dolmadığı için yuvalar silinmemeli.");
            Check(lastStatus == "Lift your finger and swipe right again.", "Parmağı kaldırın mesajı verilmeli.");

            // 600 ms dolduktan sonra gelen kaydırma (1050 + 650 = 1700 ms) -> silinmeli
            bool hValid = controller.Handle(TriggerRef.Swipe(TouchpadEdge.Bottom, SwipeDirection.Right), 1700);
            Check(hValid, "Geçerli swipe işlenmeli.");
            Check(!service.IsFilled(1) && !service.IsFilled(2), "Tüm yuvalar silinmiş olmalı.");
            Check(!controller.IsOpen, "Katman kapanmış olmalı.");
            Check(lastStatus == "All slots cleared.", "Başarı mesajı verilmeli.");
        });

        Case("clipboard_setup_rules_for_templates_and_existing_bindings", () =>
        {
            var settings = new JsonVeriModeli();
            // Yalnız "C" jesti tanımlı olsun; "V" ve "X" şablonu olmasın
            settings.ozel_sablonlar["C"] = new();

            var doc = new ProfileDocument
            {
                MigrationComplete = true,
                Gestures = new() { new("id-c", "C"), new("id-v", "V"), new("id-x", "X") },
                Bindings = new()
                {
                    // Devre dışı (Enabled = false) ama Global olan mevcut bir MultiTap(3,1) bağı olsun
                    new()
                    {
                        TriggerRef = TriggerRef.MultiTap(3, 1),
                        MacroId = "macro-paste",
                        ContextCondition = new ContextCondition(),
                        Enabled = false
                    }
                }
            };

            var refCopy = new ProfileMacroReference("macro-copy", ProfileMacroKind.System, "pano-kopyala", "Pano: kopyala");
            var refPaste = new ProfileMacroReference("macro-paste", ProfileMacroKind.System, "pano-yapistir", "Pano: yapıştır");
            var refDelete = new ProfileMacroReference("macro-delete", ProfileMacroKind.System, "pano-sil", "Pano: sil");

            var saved = new List<BindingDefinition>();
            var (added, existing) = ClipboardSetup.ApplyBindingsCore(
                settings,
                doc,
                refCopy,
                refPaste,
                refDelete,
                b => saved.Add(b));

            // MultiTap(3,1) bağı devre dışı olsa da 'existing' sayılmalı ve yeni eklenmemeli
            Check(existing == 1, "Mevcut devre dışı MultiTap bağı existing sayılmalı");

            // C şablonu olduğu için yalnız C jesti eklenmeli (1 adet ekleme)
            // V ve X şablonu olmadığı için profilde olsalar bile bağlanmamalı
            Check(added == 1, "Yalnız şablonu olan C jesti eklenmeli (added == 1)");
            Check(saved.Count == 1 && saved[0].TriggerRef.GestureId == "id-c", "Yalnız C jest bağı kaydedilmeli");
        });

        Case("layer_cancel_and_timeout", () =>
        {
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);
            IntPtr fg = (IntPtr)1;
            string lastStatus = "";
            var controller = new ClipboardLayerController(service, () => fg, s => lastStatus = s);

            controller.Open(ClipboardLayerMode.Copy, 1000);
            Check(controller.IsOpen, "Katman açık olmalı.");
            bool hCancel1 = controller.Handle(TriggerRef.MultiTap(4, 1), 1010);
            Check(hCancel1, "MultiTap(4,1) handled true olmalı.");
            Check(!controller.IsOpen, "MultiTap(4,1) katmanı kapatmalı.");

            controller.Open(ClipboardLayerMode.Copy, 2000);
            bool hCancel2 = controller.Handle(TriggerRef.Swipe(TouchpadEdge.Bottom, SwipeDirection.Left), 2010);
            Check(hCancel2, "Swipe(Bottom, Left) handled true olmalı.");
            Check(!controller.IsOpen, "Swipe(Bottom, Left) katmanı kapatmalı.");

            controller.Open(ClipboardLayerMode.Copy, 3000);
            bool hCancel3 = controller.Handle(TriggerRef.Click(1, RegionButton.Right), 3010);
            Check(hCancel3, "Click Right handled true olmalı.");
            Check(!controller.IsOpen, "Click Right katmanı kapatmalı.");

            controller.Open(ClipboardLayerMode.Copy, 4000);
            controller.Tick(4000 + 5001);
            Check(!controller.IsOpen, "Zaman aşımı katmanı kapatmalı.");

            controller.Open(ClipboardLayerMode.Copy, 10000);
            fg = (IntPtr)999;
            controller.Tick(10010);
            Check(!controller.IsOpen, "Ön plan değişimi Tick'te katmanı kapatmalı.");

            fg = (IntPtr)1;
            bool hClosed = controller.Handle(TriggerRef.Tap(1, 1), 20000);
            Check(!hClosed, "Kapalıyken Handle false dönmeli.");

            controller.Open(ClipboardLayerMode.Copy, 30000);
            bool hUnrelated = controller.Handle(TriggerRef.Swipe(TouchpadEdge.Left, SwipeDirection.Up), 30010);
            Check(!hUnrelated, "İlgisiz kenar kaydırması açıkken false dönmeli.");
            Check(controller.IsOpen, "İlgisiz tetikleyicide katman açık kalmalı.");
        });

        Case("layer_three_finger_toggle", () =>
        {
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);
            IntPtr fg = (IntPtr)1;
            string lastStatus = "";
            var controller = new ClipboardLayerController(service, () => fg, s => lastStatus = s);

            controller.Open(ClipboardLayerMode.Paste, 1000);
            Check(controller.IsOpen, "Paste açık olmalı.");
            bool h1 = controller.Handle(TriggerRef.MultiTap(3, 1), 1010);
            Check(h1, "MultiTap(3,1) handled true olmalı.");
            Check(!controller.IsOpen, "Paste açıkken MultiTap(3,1) kapatmalı.");

            controller.Open(ClipboardLayerMode.Copy, 2000);
            Check(controller.IsOpen && controller.Mode == ClipboardLayerMode.Copy, "Copy açık olmalı.");
            bool h2 = controller.Handle(TriggerRef.MultiTap(3, 1), 2010);
            Check(h2, "MultiTap(3,1) handled true olmalı.");
            Check(controller.IsOpen, "Katman açık kalmalı.");
            Check(controller.Mode == ClipboardLayerMode.Paste, "Mod Paste'e geçmiş olmalı.");
        });

        Case("toast_raised_on_copy_paste_clear_and_empty_slot", () =>
        {
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);
            var events = new List<ClipboardToastEvent>();
            service.ToastRaised += events.Add;

            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("örnek\0");
            var rCopy = service.CopySelectionAsync(2, CancellationToken.None).GetAwaiter().GetResult();
            Check(rCopy.Status == AutomationStatus.Verified, "Kopyalama başarılı olmalı.");
            Check(events.Count == 1 && events[0].Text == "Copied · Slot 2" && events[0].IsSuccess,
                $"Kopya bildirimi beklenmiyor: {events.FirstOrDefault()?.Text}");

            var rPaste = service.PasteAsync(2, backend.ForegroundWindow, CancellationToken.None).GetAwaiter().GetResult();
            Check(rPaste.Status == AutomationStatus.Dispatched, "Yapıştırma başarılı olmalı.");
            Check(events.Count == 2 && events[1].Text == "Pasted · Slot 2" && events[1].IsSuccess,
                $"Yapıştır bildirimi beklenmiyor: {events.LastOrDefault()?.Text}");

            var rEmpty = service.PasteAsync(5, backend.ForegroundWindow, CancellationToken.None).GetAwaiter().GetResult();
            Check(rEmpty.Status == AutomationStatus.Failed, "Boş yuva hata vermeli.");
            Check(events.Count == 3 && events[2].Text == "Slot 5 is empty" && !events[2].IsSuccess,
                $"Boş yuva bildirimi beklenmiyor: {events.LastOrDefault()?.Text}");

            service.Clear(2);
            Check(events.Count == 4 && events[3].Text == "Cleared · Slot 2" && events[3].IsSuccess,
                $"Silme bildirimi beklenmiyor: {events.LastOrDefault()?.Text}");

            service.ClearAll();
            Check(events.Count == 5 && events[4].Text == "All slots cleared" && events[4].IsSuccess,
                $"Tümünü sil bildirimi beklenmiyor: {events.LastOrDefault()?.Text}");
        });

        Case("slot_set_image_and_file_drop_via_provider", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ct-clip-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string pngPath = Path.Combine(tempDir, "sample.png");
                using (var bmp = new Bitmap(4, 4))
                {
                    bmp.SetPixel(0, 0, Color.Red);
                    bmp.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
                }

                string docPath = Path.Combine(tempDir, "rapor.txt");
                File.WriteAllText(docPath, "test içerik", Encoding.UTF8);

                var backend = new FakeClipboardBackend();
                var service = new ClipboardSlotService(backend);
                var provider = new ClipboardCommandProvider(service);

                // Görsel dosyası
                var imgCall = new SystemCommandCall("clipboard.slotSetText", new Dictionary<string, string>
                {
                    ["slot"] = "2",
                    ["contentKind"] = "Görsel dosyası (PNG/JPG)",
                    ["text"] = pngPath
                });
                var imgRes = provider.ExecuteAsync(imgCall, CancellationToken.None).GetAwaiter().GetResult();
                Check(imgRes.Status == AutomationStatus.Verified, "Görsel yuvaya kaydedilmeli: " + imgRes.Message);
                var imgPreview = service.Preview(2);
                Check(imgPreview.Filled && imgPreview.Kind == "image" && imgPreview.Thumbnail != null, "Görsel önizleme oluşmalı.");

                // Dosya / Klasör
                var fileCall = new SystemCommandCall("clipboard.slotSetText", new Dictionary<string, string>
                {
                    ["slot"] = "3",
                    ["contentKind"] = "Dosya / Klasör",
                    ["text"] = docPath
                });
                var fileRes = provider.ExecuteAsync(fileCall, CancellationToken.None).GetAwaiter().GetResult();
                Check(fileRes.Status == AutomationStatus.Verified, "Dosya yuvaya kaydedilmeli: " + fileRes.Message);
                var filePreview = service.Preview(3);
                Check(filePreview.Filled && filePreview.Kind == "file list" && filePreview.TextPreview.Contains("rapor.txt"),
                    $"Dosya önizleme 'rapor.txt' içermeli: {filePreview.Kind} / {filePreview.TextPreview}");

                // Olmayan dosya hata döndürmeli
                var missingRes = service.SetFileDrop(4, Path.Combine(tempDir, "yok.txt"));
                Check(missingRes.Status == AutomationStatus.Failed && !service.IsFilled(4), "Olmayan dosya hata vermeli.");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

        Case("active_mode_toggle_open_and_close", () =>
        {
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);
            IntPtr fg = (IntPtr)1;
            var controller = new ClipboardLayerController(service, () => fg, _ => { });

            controller.Open(ClipboardLayerMode.Active, 1000);
            Check(controller.IsOpen && controller.IsActiveMode, "Active mod açılmalı.");

            controller.Open(ClipboardLayerMode.Active, 1050);
            Check(!controller.IsOpen && controller.Mode == ClipboardLayerMode.None, "İkinci Active çağrısı modu kapatmalı.");

            ClipboardLayerMode receivedMode = ClipboardLayerMode.None;
            ClipboardEngine.OpenLayer = m => { receivedMode = m; return true; };
            var provider = new ClipboardCommandProvider(service);
            var call = new SystemCommandCall("clipboard.openLayer", new Dictionary<string, string> { ["mode"] = "toggle" });
            var res = provider.ExecuteAsync(call, CancellationToken.None).GetAwaiter().GetResult();
            Check(res.Status == AutomationStatus.Verified && receivedMode == ClipboardLayerMode.Active,
                $"mode='toggle' Active mod açmalı; gerçek: {receivedMode}");
        });

        Case("active_mode_persists_across_window_change_and_timeout", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Merhaba\0");
            var service = new ClipboardSlotService(backend);
            service.SetText(1, "Sabit metin");

            IntPtr fg = (IntPtr)100;
            backend.ForegroundWindow = fg;
            var controller = new ClipboardLayerController(service, () => fg, _ => { }, timeoutMs: 2000);

            controller.Open(ClipboardLayerMode.Active, 1000);
            Check(controller.IsActiveMode, "Active mod açılmalı.");

            // Pencere değişti ve süre doldu — mod kapanmamalı!
            fg = (IntPtr)200;
            backend.ForegroundWindow = fg;
            controller.Tick(99999);
            Check(controller.IsOpen && controller.IsActiveMode, "Active mod odak değişiminde ve zaman aşımında kapanmamalı.");

            bool handled = controller.Handle(TriggerRef.Tap(1, 1), 100000);
            Check(handled, "1x tap handled true olmalı.");
            controller.LastOperation?.GetAwaiter().GetResult();
            Check(backend.SendPasteCount == 1, "Yeni öndeki pencereye yapıştırma yapılmalı.");
            Check(controller.IsOpen && controller.IsActiveMode, "Yapıştırma sonrası Active mod açık kalmalı.");
        });

        Case("active_mode_common_gesture_language", () =>
        {
            var backend = new FakeClipboardBackend();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Slot2\0");
            int copyCount = 0;
            backend.OnSendCopy = () => copyCount++;
            var service = new ClipboardSlotService(backend);
            IntPtr fg = (IntPtr)1;
            backend.ForegroundWindow = fg;
            var controller = new ClipboardLayerController(service, () => fg, _ => { },
                clearAllConfirmMode: () => ClipboardPolicy.ConfirmDirect);

            controller.Open(ClipboardLayerMode.Active, 1000);

            // 2x tap = copy/overwrite (stays open)
            Check(controller.Handle(TriggerRef.Tap(2, 2), 1010), "2x tap handled olmalı.");
            controller.LastOperation?.GetAwaiter().GetResult();
            Check(copyCount == 1 && service.IsFilled(2) && controller.IsActiveMode, "2x tap kopyalayıp açık kalmalı.");

            // 1x tap = paste (stays open)
            Check(controller.Handle(TriggerRef.Tap(2, 1), 1020), "1x tap handled olmalı.");
            controller.LastOperation?.GetAwaiter().GetResult();
            Check(backend.SendPasteCount == 1 && controller.IsActiveMode, "1x tap yapıştırıp açık kalmalı.");

            // 1F hold = clear slot (stays open)
            service.SetText(3, "Silinmeyecek");
            Check(controller.Handle(TriggerRef.Hold(2), 1030), "Hold(2) handled olmalı.");
            Check(!service.IsFilled(2) && service.IsFilled(3) && controller.IsActiveMode, "Hold yalnız ilgili slotu silip açık kalmalı.");

            // 2F hold = clear all (stays open)
            service.SetText(1, "Bir");
            Check(controller.Handle(TriggerRef.MultiHold(2), 1040), "MultiHold(2) handled olmalı.");
            Check(!service.IsFilled(1) && !service.IsFilled(3) && controller.IsActiveMode, "MultiHold(2) tüm slotları silip açık kalmalı.");

            // 3F tap = exit
            Check(controller.Handle(TriggerRef.MultiTap(3, 1), 1050), "MultiTap(3,1) handled olmalı.");
            Check(!controller.IsOpen, "MultiTap(3,1) Active modu kapatmalı.");
        });

        Case("active_mode_hybrid_5_slot_mapping", () =>
        {
            var expected = new (HybridZoneId Zone, HybridZoneMode Mode, bool HasSlot, int Slot)[]
            {
                (HybridZoneId.K1, HybridZoneMode.Aktif, true, 1),
                (HybridZoneId.TopCenter, HybridZoneMode.Aktif, true, 2),
                (HybridZoneId.K2, HybridZoneMode.Aktif, true, 3),
                (HybridZoneId.LeftRail, HybridZoneMode.Aktif, true, 4),
                (HybridZoneId.RightRail, HybridZoneMode.Aktif, true, 5),
                (HybridZoneId.Center, HybridZoneMode.FareAlani, false, 0),
                (HybridZoneId.BottomCenter, HybridZoneMode.FareAlani, false, 0),
                (HybridZoneId.K3, HybridZoneMode.FareAlani, false, 0),
                (HybridZoneId.K4, HybridZoneMode.FareAlani, false, 0)
            };

            foreach (var (zone, mode, hasSlot, slot) in expected)
            {
                Check(ClipboardLayer.ResolveHybridZoneMode(zone) == mode, $"{zone} modu {mode} olmalı.");
                bool ok = ClipboardLayer.TryGetHybridSlot(zone, out int actualSlot);
                Check(ok == hasSlot && actualSlot == slot, $"{zone} slot eşlemesi hatalı: ok={ok}, slot={actualSlot}");
            }
        });

        Case("multi_contact_two_finger_still_hold_only_when_enabled_and_scroll_safe", () =>
        {
            static TouchpadReport Two(float x1, float y1, float x2, float y2, bool touching)
                => new((IntPtr)1, new List<TouchpadContact>
                {
                    new(1, new PointF2D(x1, y1), touching, true),
                    new(2, new PointF2D(x2, y2), touching, true)
                }, touching ? 2 : 0, false, false, false, true);

            var events = new List<MultiFingerGesture>();
            var mc = new MultiContactClassifier();
            mc.Recognized += g => events.Add(g);

            // 1) AllowTwoFingerHold = false iken sessiz kalmalı
            mc.Process(Two(300, 400, 600, 400, true), 100);
            mc.Process(Two(302, 401, 601, 401, true), 1400);
            mc.Process(Two(302, 401, 601, 401, false), 1450);
            Check(events.Count == 0, "AllowTwoFingerHold kapalıyken 2F hold tetiklenmemeli.");

            // 2) AllowTwoFingerHold = true ve hareketsiz >= 1200ms iken MultiHold(2) vermeli
            mc.AllowTwoFingerHold = true;
            mc.Process(Two(300, 400, 600, 400, true), 2000);
            mc.Process(Two(303, 402, 602, 401, true), 3300);
            mc.Process(Two(303, 402, 602, 401, false), 3350);
            Check(events.Count == 1 && events[0].Kind == MultiFingerKind.Hold && events[0].Fingers == 2,
                $"Hareketsiz 2F hold bekleniyordu; sayı={events.Count}");

            // 3) Kaydırıp başa dönen (scroll-and-return) hareket reddedilmeli
            events.Clear();
            mc.Process(Two(300, 400, 600, 400, true), 4000);
            mc.Process(Two(300, 520, 600, 520, true), 4500);
            mc.Process(Two(300, 400, 600, 400, true), 5400);
            mc.Process(Two(300, 400, 600, 400, false), 5450);
            Check(events.Count == 0, "Scroll-and-return hareketi 2F hold olarak sayılmamalı.");
        });

        Case("active_mode_clear_all_confirm_and_direct", () =>
        {
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);
            service.SetText(1, "Keep1");
            service.SetText(2, "Keep2");
            IntPtr fg = (IntPtr)1;
            string mode = ClipboardPolicy.ConfirmAsk;
            var controller = new ClipboardLayerController(service, () => fg, _ => { }, clearAllConfirmMode: () => mode);

            controller.Open(ClipboardLayerMode.Active, 1000);
            Check(controller.Handle(TriggerRef.MultiHold(2), 1100), "First MultiHold handled.");
            Check(controller.ClearAllPending && service.IsFilled(1) && service.IsFilled(2), "Confirm mode must not wipe on first MultiHold.");

            // Expire confirmation window (> 5s)
            controller.Tick(7000);
            Check(!controller.ClearAllPending, "ClearAllPending must expire after 5s.");

            // Arm + confirm within 5s
            controller.Handle(TriggerRef.MultiHold(2), 8000);
            Check(controller.ClearAllPending && service.IsFilled(1), "Second arm should wait.");
            controller.Handle(TriggerRef.MultiHold(2), 9500);
            Check(!controller.ClearAllPending && !service.IsFilled(1) && !service.IsFilled(2), "Second hold must clear all slots.");

            // Direct mode wipes immediately
            service.SetText(3, "GoneNow");
            mode = ClipboardPolicy.ConfirmDirect;
            controller.Handle(TriggerRef.MultiHold(2), 10000);
            Check(!service.IsFilled(3), "Direct mode must clear immediately.");
        });

        Case("active_mode_on_mode_close_and_ttl_preserve_manual_source", () =>
        {
            DateTime now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend, utcNow: () => now);
            service.SetText(1, "ManualTemplate", ClipboardSlotSource.Manual);
            service.SetText(2, "ActiveSnippet", ClipboardSlotSource.ActiveMode);
            Check(service.GetSlotSource(1) == ClipboardSlotSource.Manual && service.GetSlotSource(2) == ClipboardSlotSource.ActiveMode, "Sources recorded.");

            string clearMode = ClipboardPolicy.ClearOnModeClose;
            int mins = 10;
            IntPtr fg = (IntPtr)1;
            var controller = new ClipboardLayerController(service, () => fg, _ => { },
                clearMode: () => clearMode, clearMinutes: () => mins);

            controller.Open(ClipboardLayerMode.Active, 1000);
            controller.Close("test");
            Check(service.IsFilled(1) && !service.IsFilled(2), "on_mode_close must clear ActiveMode only and preserve Manual.");

            // TTL purge must preserve Manual slot 1 while purging expired ActiveMode slot 3 and keeping fresh slot 4
            service.SetText(3, "OldSlot", ClipboardSlotSource.ActiveMode);
            now = now.AddMinutes(5);
            service.SetText(4, "FreshSlot", ClipboardSlotSource.ActiveMode);
            clearMode = ClipboardPolicy.ClearTtl;
            now = now.AddMinutes(6); // slot 1 is 11m old (Manual), slot 3 is 11m old (>=10m), slot 4 is 6m old (<10m)
            controller.Tick(2000);
            Check(service.IsFilled(1) && !service.IsFilled(3) && service.IsFilled(4),
                "TTL must preserve Manual slot 1, purge expired ActiveMode slot 3, and keep fresh slot 4.");
        });

        Case("active_mode_auto_capture_empty_fifo_and_ignores_own_and_private", () =>
        {
            DateTime now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
            var backend = new FakeClipboardBackend { SequenceNumber = 10 };
            var service = new ClipboardSlotService(backend, utcNow: () => now);

            // Manual slot 1 must never be overwritten by FIFO
            service.SetText(1, "Manual1", ClipboardSlotSource.Manual);

            // Fill slots 2..6 via auto-capture
            for (int i = 2; i <= 6; i++)
            {
                now = now.AddSeconds(5);
                backend.SequenceNumber++;
                backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes($"Auto{i}\0");
                bool cap = service.CaptureAutoIfExternal(out int slot);
                Check(cap && slot == i, $"Expected empty slot {i}, got cap={cap} slot={slot}");
            }

            // Duplicate sequence must be ignored
            Check(!service.CaptureAutoIfExternal(out _), "Duplicate sequence must be ignored.");

            // Duplicate text with incremented sequence (OLE delayed format synthesis) must be ignored
            backend.SequenceNumber++;
            backend.Formats.Clear();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Auto6\0");
            Check(!service.CaptureAutoIfExternal(out _), "Duplicate text with incremented sequence must be ignored.");

            // FIFO: oldest ActiveMode is slot 2 (slot 1 is Manual!)
            now = now.AddSeconds(5);
            backend.SequenceNumber++;
            backend.Formats.Clear();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("AutoFIFO\0");
            Check(service.CaptureAutoIfExternal(out int fifoSlot) && fifoSlot == 2 && service.GetFullText(1) == "Manual1",
                $"FIFO should replace oldest ActiveMode slot 2 and preserve Manual1; got slot={fifoSlot}");

            // Duplicate image with incremented sequence must be ignored
            now = now.AddSeconds(5);
            backend.SequenceNumber++;
            backend.Formats.Clear();
            backend.Formats[Win32ClipboardBackend.FormatDib] = Create2x2Dib32();
            Check(service.CaptureAutoIfExternal(out int imgSlot) && imgSlot == 3, $"First image should capture into slot 3, got {imgSlot}");
            backend.SequenceNumber++;
            backend.Formats.Clear();
            backend.Formats[Win32ClipboardBackend.FormatDib] = Create2x2Dib32();
            Check(!service.CaptureAutoIfExternal(out _), "Duplicate image with incremented sequence must be ignored.");

            // Own Load write must be ignored
            service.Load(1);
            Check(!service.CaptureAutoIfExternal(out _), "Own Load write sequence must be ignored.");

            // Private clipboard must be ignored
            backend.SequenceNumber++;
            backend.IsPrivate = true;
            Check(!service.CaptureAutoIfExternal(out _), "Private clipboard content must not be auto-captured.");
            backend.IsPrivate = false;

            // After ClearAll, previously captured content can be captured again
            service.ClearAll();
            backend.SequenceNumber++;
            backend.Formats.Clear();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("AutoFIFO\0");
            Check(service.CaptureAutoIfExternal(out int afterClearSlot) && afterClearSlot == 1,
                $"After ClearAll, same text should capture again into slot 1, got {afterClearSlot}");

            // After ClearBySource, same content can be captured again immediately
            Check(service.ClearBySource(ClipboardSlotSource.ActiveMode) == 1, "ClearBySource should clear slot 1.");
            backend.SequenceNumber++;
            Check(service.CaptureAutoIfExternal(out int afterSourceSlot) && afterSourceSlot == 1,
                $"After ClearBySource, same text should capture again into slot 1, got {afterSourceSlot}");

            // After PurgeExpired, same content can be captured again immediately
            now = now.AddMinutes(10);
            Check(service.PurgeExpired(TimeSpan.FromMinutes(5)) == 1, "PurgeExpired should clear expired slot 1.");
            backend.SequenceNumber++;
            Check(service.CaptureAutoIfExternal(out int afterPurgeSlot) && afterPurgeSlot == 1,
                $"After PurgeExpired, same text should capture again into slot 1, got {afterPurgeSlot}");

            // Auto-capture must yield while CopySelectionAsync is in progress (closes 30ms race window)
            bool autoCapturedDuringCopy = false;
            backend.OnSendCopy = () =>
            {
                backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("DuringCopyRace\0");
                autoCapturedDuringCopy = service.CaptureAutoIfExternal(out _);
            };
            var copyRes = service.CopySelectionAsync(2, CancellationToken.None, ClipboardSlotSource.ActiveMode).GetAwaiter().GetResult();
            backend.OnSendCopy = null;
            Check(copyRes.Status == AutomationStatus.Verified && !autoCapturedDuringCopy && service.GetFullText(2) == "DuringCopyRace",
                $"CopySelectionAsync must suppress concurrent auto-capture: auto={autoCapturedDuringCopy}, slot2='{service.GetFullText(2)}'");
            Check(!service.CaptureAutoIfExternal(out _), "Duplicate auto-capture right after CopySelectionAsync must be ignored.");
        });

        Case("clipboard_history_log_privacy_image_placeholder_and_quota", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ct-clip-hist-" + Guid.NewGuid().ToString("N"));
            try
            {
                DateTime now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
                var log = new ClipboardHistoryLog(tempDir, maxLogBytes: 500, retentionDays: 14, maxImages: 2, maxImageBytes: 100L << 20, utcNow: () => now);
                var backend = new FakeClipboardBackend { SequenceNumber = 1 };
                var service = new ClipboardSlotService(backend, utcNow: () => now, historyLog: log, historyEnabled: () => true, historySaveImages: () => false);

                // 1) Privacy-marked content must never be written to log
                backend.IsPrivate = true;
                var privRes = service.CaptureCurrent(1, ClipboardSlotSource.ActiveMode);
                Check(privRes.Status == AutomationStatus.Failed && !File.Exists(log.LogFilePath), "Private content must never enter history log.");
                backend.IsPrivate = false;

                // 2) Image without file path writes [image: WxH, KB] when saveImages=false
                backend.Formats.Clear();
                backend.Formats[Win32ClipboardBackend.FormatDib] = Create2x2Dib32();
                service.CaptureCurrent(2, ClipboardSlotSource.ActiveMode);
                string firstJsonl = File.ReadAllText(log.LogFilePath);
                Check(firstJsonl.Contains("[image: 2x2,"), $"Expected image placeholder in JSONL: {firstJsonl}");

                // 3) saveImages=true enforces maxImages=2 quota
                var imgService = new ClipboardSlotService(backend, utcNow: () => now, historyLog: log, historyEnabled: () => true, historySaveImages: () => true);
                for (int i = 0; i < 4; i++)
                {
                    now = now.AddSeconds(1);
                    imgService.CaptureCurrent(3, ClipboardSlotSource.ActiveMode);
                }
                var savedPngs = Directory.GetFiles(log.ImageDirPath, "*.png");
                Check(savedPngs.Length <= 2, $"Image quota (2) exceeded: {savedPngs.Length}");

                // 4) ClearAll removes log and images
                log.ClearAll();
                Check(Directory.GetFiles(tempDir, "pano-gecmisi*.jsonl").Length == 0 && Directory.GetFiles(log.ImageDirPath, "*.png").Length == 0,
                    "ClearAll must remove JSONL and saved images.");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

        Case("clipboard_history_log_default_follows_settings_directory", () =>
        {
            string prevSettingsPath = AyarlarYoneticisi.DosyaYolu;
            string tempDir = Path.Combine(Path.GetTempPath(), "ct-clip-default-" + Guid.NewGuid().ToString("N"));
            try
            {
                AyarlarYoneticisi.Yapilandir(Path.Combine(tempDir, "ayarlar.json"));
                string resolved = ClipboardHistoryLog.ResolveDefaultDirectory();
                Check(string.Equals(Path.GetFullPath(resolved), Path.GetFullPath(tempDir), StringComparison.OrdinalIgnoreCase),
                    $"Expected history log dir '{tempDir}', got '{resolved}'.");
                Check(string.Equals(Path.GetFullPath(ClipboardHistoryLog.Default.BaseDirectory), Path.GetFullPath(tempDir), StringComparison.OrdinalIgnoreCase),
                    $"Expected Default.BaseDirectory '{tempDir}', got '{ClipboardHistoryLog.Default.BaseDirectory}'.");
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(prevSettingsPath))
                    AyarlarYoneticisi.Yapilandir(prevSettingsPath);
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        });

        Case("clipboard_overlay_positions_and_toast_avoid_ebru_overlap", () =>
        {
            var fullBounds = new Rectangle(0, 0, 1536, 960);
            var safe96 = ClipboardPolicy.AdjustWorkingAreaForTaskbar(fullBounds, fullBounds, 96);
            Check(fullBounds.Bottom - safe96.Bottom >= 56, $"Expected >=56px reserve at 96 DPI, got {fullBounds.Bottom - safe96.Bottom}");

            var safe120 = ClipboardPolicy.AdjustWorkingAreaForTaskbar(fullBounds, fullBounds, 120);
            Check(fullBounds.Bottom - safe120.Bottom >= 70, $"Expected >=70px reserve at 120 DPI, got {fullBounds.Bottom - safe120.Bottom}");

            var normalWa = new Rectangle(0, 0, 1920, 1040);
            var full1920 = new Rectangle(0, 0, 1920, 1080);
            Check(ClipboardPolicy.AdjustWorkingAreaForTaskbar(full1920, normalWa, 96) == normalWa,
                "WorkingArea with taskbar already excluded must stay unchanged.");

            var ebruArea = new Rectangle(safe120.Right - 420, safe120.Bottom - 252, 420, 252);

            foreach (var pos in new[] { "bottom-right", "bottom-left", "top-left", "top-right", "left-strip" })
            {
                var (loc, sz) = ClipboardPolicy.CalculateOverlayBounds(safe120, pos, 364, 196, 184);
                var rect = new Rectangle(loc, sz);
                Check(safe120.Contains(rect), $"Overlay {pos} must stay inside safe working area: {rect}");
                if (pos == "left-strip")
                    Check(sz.Width == 184 && sz.Height >= 320, $"Left strip must be 184px wide vertical bar: {sz}");
            }

            var toastSize = new Size(200, 34);
            var toastLoc = ClipboardPolicy.CalculateToastLocation(safe120, toastSize);
            var toastRect = new Rectangle(toastLoc, toastSize);
            Check(safe120.Contains(toastRect) && !toastRect.IntersectsWith(ebruArea),
                $"Toast must stay inside safe working area and not overlap bottom-right Ebru overlay: toast={toastRect}, ebru={ebruArea}");
        });

        Case("active_mode_busy_status_and_close_resets_flash_and_pending", () =>
        {
            var statuses = new List<string>();
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);
            IntPtr fg = (IntPtr)1;
            var controller = new ClipboardLayerController(service, () => fg, s => statuses.Add(s));

            controller.Open(ClipboardLayerMode.Active, 1000);
            controller.SetFlash(2, "Copied", true, 1000);
            Check(controller.SlotFlash.HasValue, "SlotFlash must be set.");
            controller.Tick(1900);
            Check(!controller.SlotFlash.HasValue, "SlotFlash must expire after 800ms.");

            // Missing foreground window on paste gives clear flash instead of crash
            fg = IntPtr.Zero;
            controller.Handle(TriggerRef.Tap(1, 1), 2000);
            Check(statuses.Any(s => s.Contains("No active foreground window")) && controller.SlotFlash?.Ok == false,
                "Missing foreground window on paste must report status and error flash.");

            // Closing clears flash and pending state
            controller.Close("mode changed");
            Check(!controller.IsOpen && !controller.SlotFlash.HasValue && !controller.ClearAllPending,
                "Close must clear mode, flash, and pending confirmation.");
        });

        Case("p1_15_capture_preview_for_paint_survives_concurrent_clear", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ct_p1_15_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string pngPath = Path.Combine(tempDir, "sample.png");
                using (var bmp = new Bitmap(24, 18))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.CornflowerBlue);
                    bmp.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
                }

                var backend = new FakeClipboardBackend();
                var service = new ClipboardSlotService(backend);
                var setRes = service.SetImageFromFile(1, pngPath);
                Check(setRes.Status == AutomationStatus.Verified, "Test görseli yuvaya yüklenmeli: " + setRes.Message);

                var paintPreview = service.CapturePreviewForPaint(1);
                using var thumb = paintPreview.Thumbnail;
                Check(thumb != null, "CapturePreviewForPaint klon thumbnail döndürmeli.");

                var clearRes = service.Clear(1);
                Check(clearRes.Status == AutomationStatus.Verified, "Yuva temizlenebilmeli.");

                // İç bitmap dispose edildikten sonra klon hala geçerli ve çizilebilir olmalı.
                Check(thumb!.Width > 0 && thumb.Height > 0, "Klon thumbnail Clear() sonrası geçerli kalmalı.");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

        Case("p2_6_paste_aborts_before_clobbering_clipboard_when_foreground_changes", () =>
        {
            var backend = new FakeClipboardBackend();
            var service = new ClipboardSlotService(backend);

            var saveRes = service.SetText(1, "Yuva Metni");
            Check(saveRes.Status == AutomationStatus.Verified, "Yuva 1 metin kaydı başarılı olmalı.");

            backend.Formats.Clear();
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("Mevcut Pano\0");
            backend.SendPasteCount = 0;
            backend.ForegroundWindow = (IntPtr)0x2222;

            var pasteRes = service.PasteAsync(1, expectedForeground: (IntPtr)0x1111, CancellationToken.None).GetAwaiter().GetResult();
            Check(pasteRes.Status == AutomationStatus.Failed && !pasteRes.Sent, "Hedef pencere değiştiğinde yapıştırma Failed/Sent=false dönmeli.");
            Check(backend.SendPasteCount == 0, "SendPaste çağrılmamalı.");
            Check(backend.Formats.TryGetValue(Win32ClipboardBackend.FormatUnicodeText, out var bytes)
                && Encoding.Unicode.GetString(bytes).TrimEnd('\0') == "Mevcut Pano",
                "Hedef pencere değiştiğinde mevcut sistem panosu ezilmemeli.");
        });

        Case("subwave_2a_delayed_copy_rejected_after_clear_or_close_fix13", () =>
        {
            var backend = new FakeClipboardBackend { AutoIncrementSequenceOnCopy = false, SequenceNumber = 500 };
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("OldDelayed\0");
            var service = new ClipboardSlotService(backend, copyTimeoutMs: 500);

            var copyStarted = new ManualResetEventSlim(false);
            backend.OnSendCopy = () => copyStarted.Set();

            var copyTask = Task.Run(() => service.CopySelectionAsync(1, CancellationToken.None, ClipboardSlotSource.ActiveMode));
            Check(copyStarted.Wait(1000), "Delayed copy must start.");

            // Supersede slot 1 with Clear + new value before the delayed clipboard sequence arrives.
            service.Clear(1);
            service.SetText(1, "NewData", ClipboardSlotSource.Manual);
            backend.SequenceNumber = 501;

            var copyResult = copyTask.GetAwaiter().GetResult();
            Check(copyResult.Status == AutomationStatus.Cancelled, $"Superseded copy must return Cancelled, got {copyResult.Status}.");
            Check(service.GetFullText(1) == "NewData", $"New slot data must survive delayed copy, got '{service.GetFullText(1)}'.");

            // Also verify ActiveMode Close cancels an in-flight copy.
            backend.SequenceNumber = 600;
            backend.Formats[Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes("AfterClose\0");
            var copy2Started = new ManualResetEventSlim(false);
            backend.OnSendCopy = () => copy2Started.Set();
            var controller = new ClipboardLayerController(service, () => (IntPtr)0x1234, _ => { });
            controller.Open(ClipboardLayerMode.Active, 1000);
            Check(controller.Handle(TriggerRef.Tap(2, 2), 1010), "Double tap in Active mode starts copy.");
            Check(copy2Started.Wait(1000), "Active mode copy must start.");
            controller.Close("exited");
            try { controller.LastOperation?.GetAwaiter().GetResult(); } catch { }
            Check(!service.IsFilled(2), "Closed ActiveMode copy must not write into slot 2.");
        });

        Case("subwave_2a_clipboard_tap_does_not_leak_after_close_fix14", () =>
        {
            TapManager.ResetTapQueue();
            TapManager.RegisterSlotTap(1);
            Check(TapManager.IsRecordingTap, "RegisterSlotTap must begin a pending tap sequence.");
            TapManager.ResetTapQueue();
            Check(!TapManager.IsRecordingTap, "Closing/resetting must cancel pending clipboard tap sequence.");
            // Advancing clock after reset must not leave any recording state behind.
            TapManager.Tick(Environment.TickCount64 + 1000, false);
            Check(!TapManager.IsRecordingTap, "No pending tap should remain after timeout tick.");
        });
        Case("subwave_3d_history_clear_reports_locked_file_and_succeeds_after_unlock_fix16", () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "ct-fix16-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var log = new ClipboardHistoryLog(dir);
                string f1 = Path.Combine(dir, "pano-gecmisi.jsonl");
                string f2 = Path.Combine(dir, "pano-gecmisi-20260101.jsonl");
                string keep = Path.Combine(dir, "keep.txt");
                File.WriteAllText(f1, "{\"t\":\"1\"}\n");
                File.WriteAllText(f2, "{\"t\":\"2\"}\n");
                File.WriteAllText(keep, "untouched");

                ClipboardHistoryClearResult partial;
                using (var locked = new FileStream(f1, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    partial = log.ClearAll();
                }
                Check(!partial.Ok && partial.DeletedCount == 1 && partial.FailedCount == 1,
                    $"Partial clear must report failure with counts; ok={partial.Ok}, del={partial.DeletedCount}, fail={partial.FailedCount}");
                Check(File.Exists(f1) && !File.Exists(f2) && File.Exists(keep),
                    "Locked file and unrelated keep.txt must remain; unlocked history file must be deleted.");

                var unlocked = log.ClearAll();
                Check(unlocked.Ok && unlocked.DeletedCount == 1 && unlocked.FailedCount == 0 && !File.Exists(f1) && File.Exists(keep),
                    $"Second clear after unlock must complete; ok={unlocked.Ok}, del={unlocked.DeletedCount}, fail={unlocked.FailedCount}");

                var empty = log.ClearAll();
                Check(empty.Ok && empty.DeletedCount == 0 && empty.FailedCount == 0,
                    $"Empty history clear must succeed; ok={empty.Ok}, del={empty.DeletedCount}, fail={empty.FailedCount}");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });

        Console.WriteLine($"Clipboard tests: {_total - _failures}/{_total}");
        return _failures > 0 ? 1 : 0;
    }

    private static byte[] Create2x2Dib32()
    {
        // 40 bayt BITMAPINFOHEADER + 2x2 piksel x 4 bayt BGRA = 56 bayt
        byte[] dib = new byte[40 + 16];

        // biSize = 40
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        // biWidth = 2
        BitConverter.GetBytes(2).CopyTo(dib, 4);
        // biHeight = 2
        BitConverter.GetBytes(2).CopyTo(dib, 8);
        // biPlanes = 1
        BitConverter.GetBytes((ushort)1).CopyTo(dib, 12);
        // biBitCount = 32
        BitConverter.GetBytes((ushort)32).CopyTo(dib, 14);
        // biCompression = 0 (BI_RGB)
        BitConverter.GetBytes(0).CopyTo(dib, 16);
        // biSizeImage = 16
        BitConverter.GetBytes(16).CopyTo(dib, 20);

        // Piksel verisi (offset 40): 4 piksel BGRA
        for (int i = 40; i < 56; i += 4)
        {
            dib[i + 0] = 0xFF; // Blue
            dib[i + 1] = 0x30; // Green
            dib[i + 2] = 0x10; // Red
            dib[i + 3] = 0xFF; // Alpha
        }

        return dib;
    }
}

internal sealed class FakeClipboardBackend : IClipboardBackend
{
    private uint _sequenceNumber = 100;

    public uint SequenceNumber
    {
        get => _sequenceNumber;
        set => _sequenceNumber = value;
    }

    public Dictionary<string, byte[]> Formats { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsPrivate { get; set; }
    public bool AutoIncrementSequenceOnCopy { get; set; } = true;
    public bool SendCopyResult { get; set; } = true;

    public int SendPasteCount { get; set; }
    public bool SendPasteResult { get; set; } = true;

    public IntPtr ForegroundWindow { get; set; } = (IntPtr)0x1234;

    public Action? OnSendCopy { get; set; }

    public bool TryRead(out Dictionary<string, byte[]> formats, out string error)
    {
        if (IsPrivate)
        {
            formats = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            error = "Bu içerik gizli olarak işaretli (ör. parola yöneticisi); yuvaya alınmadı.";
            return false;
        }

        if (Formats.Count == 0)
        {
            formats = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            error = "Panoda desteklenen metin/görsel yok.";
            return false;
        }

        formats = new Dictionary<string, byte[]>(Formats, StringComparer.OrdinalIgnoreCase);
        error = "";
        return true;
    }

    public bool TryWrite(IReadOnlyDictionary<string, byte[]> formats, out string error)
    {
        if (formats == null || formats.Count == 0)
        {
            error = "Yazılacak pano biçimi yok.";
            return false;
        }

        Formats.Clear();
        foreach (var kvp in formats)
        {
            Formats[kvp.Key] = kvp.Value;
        }

        _sequenceNumber++;
        error = "";
        return true;
    }

    public bool SendCopy()
    {
        if (!SendCopyResult)
        {
            return false;
        }

        if (AutoIncrementSequenceOnCopy)
        {
            _sequenceNumber++;
        }

        OnSendCopy?.Invoke();
        return true;
    }

    public bool SendPaste()
    {
        SendPasteCount++;
        return SendPasteResult;
    }
}

internal sealed class StashTestLocalHost(FakeClipboardBackend backend) : IMacroLocalHost, IMacroClipboardHost
{
    public IClipboardBackend ClipboardBackend => backend;
    public string? ClipboardText() => backend.Formats.TryGetValue(Win32ClipboardBackend.FormatUnicodeText, out var b) ? Encoding.Unicode.GetString(b).TrimEnd('\0') : null;
    public void SetClipboard(string text) => backend.TryWrite(new Dictionary<string, byte[]> { [Win32ClipboardBackend.FormatUnicodeText] = Encoding.Unicode.GetBytes(text + "\0") }, out _);
    public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Task.FromResult<string?>(null);
    public void Notify(string title, string text) { }
    public void Open(string path, string arguments) { }
    public string? ForegroundApp() => null;
}
