#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;

namespace CustomTouchpad;

internal sealed record FailureWindowInfo(
    long Hwnd,
    string Title,
    string ClassName,
    int Pid,
    string ProcessName,
    string ExecutablePath,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsMinimized,
    bool IsHung,
    int Cloaked,
    bool IsElevated,
    long GuiFocusHwnd,
    long GuiActiveHwnd,
    long GuiCaretHwnd);

internal sealed record FailureVisibleWindow(
    long Hwnd,
    string Title,
    string ClassName,
    string ProcessName,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsMinimized);

internal sealed record FailureBundleSummary(
    string FolderName,
    string FolderPath,
    string CapturedLocal,
    string MacroId,
    string MacroName,
    string Trigger,
    string Status,
    string Message,
    string PrimaryHint,
    bool HasScreenshot,
    bool HasUiaSummary);

internal interface IFailureSnapshotProvider
{
    FailureWindowInfo? CaptureForeground();
    IReadOnlyList<FailureVisibleWindow> CaptureVisibleWindows(int maxCount);
    string? CaptureUiaSummary(long hwnd, int maxNodes, int timeoutMs);
    byte[]? CaptureAnnotatedPng(FailureWindowInfo? fg, string bannerText);
}

internal static class MacroFailureBundle
{
    public const int MaxRetainedBundles = 25;
    private static int _activeBackgroundCaptures;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions ReadJsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static string RootFolder
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(MacroTrace.Folder))
                return Path.Combine(MacroTrace.Folder, "hata-paketleri");
            string baseDir = Path.GetDirectoryName(AyarlarYoneticisi.DosyaYolu)
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CustomTouchpad");
            return Path.Combine(baseDir, "gunluk", "hata-paketleri");
        }
    }

    public static bool IsFailureStatus(AutomationStatus status)
        => status is AutomationStatus.Failed or AutomationStatus.Stopped or AutomationStatus.Unsupported;

    public static List<string> AnalyzeHints(
        AutomationMacroDefinition macro,
        AutomationRunResult run,
        FailureWindowInfo? fg,
        IReadOnlyList<FailureVisibleWindow> visible,
        bool? selfElevatedOverride = null)
    {
        var hints = new List<string>();
        bool selfElevated = selfElevatedOverride ?? Environment.IsPrivilegedProcess;

        if (fg != null)
        {
            if (fg.IsElevated && !selfElevated)
                hints.Add("UIPI: Foreground window is elevated (Administrator); SendInput / clicks may be blocked.");
            if (fg.IsHung)
                hints.Add("Foreground window is not responding (Hung).");
            if (fg.Cloaked != 0)
                hints.Add($"Foreground window is hidden/cloaked by DWM (DWMWA_CLOAKED={fg.Cloaked}).");
            if (fg.Width > 0 && fg.Height > 0 && fg.Width < 420 && fg.Height < 420)
                hints.Add($"Small window/splash/dialog in foreground ({fg.Width}×{fg.Height}).");

            if (macro.Target.Windows is { } targetWin && !string.IsNullOrWhiteSpace(targetWin.ExecutablePath))
            {
                string expectedExe = Path.GetFileNameWithoutExtension(targetWin.ExecutablePath);
                string fgProc = Path.GetFileNameWithoutExtension(fg.ProcessName);
                if (!string.IsNullOrWhiteSpace(expectedExe) && !string.IsNullOrWhiteSpace(fgProc)
                    && !string.Equals(expectedExe, fgProc, StringComparison.OrdinalIgnoreCase))
                {
                    string titleLabel = string.IsNullOrWhiteSpace(fg.Title) ? "(untitled)" : fg.Title;
                    hints.Add($"Focus mismatch: Macro expects '{expectedExe}' but foreground is '{fgProc}' ({titleLabel}).");
                }
            }
        }
        else if (visible.Count == 0)
        {
            hints.Add("Foreground window could not be read.");
        }

        string msg = run.Message ?? "";
        if (msg.Contains("zaman aşımı", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("hazır olmadı", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("timeout", StringComparison.OrdinalIgnoreCase))
        {
            hints.Add("Timeout: Target window or element was not ready in time.");
        }

        if (run.IdentityMismatch != IdentityMismatch.None)
            hints.Add($"Window identity mismatch ({run.IdentityMismatch}).");

        if (hints.Count == 0 && !string.IsNullOrWhiteSpace(msg))
            hints.Add(msg);

        return hints;
    }

    public static FailureBundleSummary? CaptureCore(
        string rootFolder,
        AutomationMacroDefinition macro,
        TriggerRef trigger,
        AutomationRunResult run,
        IFailureSnapshotProvider provider,
        DateTime? utcNow = null,
        int maxRetained = MaxRetainedBundles,
        bool? selfElevatedOverride = null)
    {
        if (string.IsNullOrWhiteSpace(rootFolder)) return null;
        Directory.CreateDirectory(rootFolder);

        DateTime nowUtc = utcNow ?? DateTime.UtcNow;
        DateTime nowLocal = nowUtc.ToLocalTime();
        string safeId = SanitizeSegment(macro.Id);
        string folderName = $"{nowLocal:yyyyMMdd-HHmmss-fff}_{safeId}";
        string bundleDir = Path.Combine(rootFolder, folderName);
        int suffix = 1;
        while (Directory.Exists(bundleDir))
        {
            folderName = $"{nowLocal:yyyyMMdd-HHmmss-fff}_{safeId}_{suffix++}";
            bundleDir = Path.Combine(rootFolder, folderName);
        }
        Directory.CreateDirectory(bundleDir);

        FailureWindowInfo? fg = null;
        IReadOnlyList<FailureVisibleWindow> visible = Array.Empty<FailureVisibleWindow>();
        string? uiaSummary = null;
        byte[]? pngBytes = null;
        var snapshotWarnings = new List<string>();

        void RecordSnapshotFailure(string stage, Exception ex)
        {
            snapshotWarnings.Add($"Tanı görüntüsü alınamadı ({stage}: {ex.GetType().Name}).");
            MacroTrace.Warn("diagnostics", "failure.snapshot-partial", $"Hata paketi yakalama adımı başarısız ({stage}).", error: ex);
        }

        try { fg = provider.CaptureForeground(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { RecordSnapshotFailure("CaptureForeground", ex); }
        try { visible = provider.CaptureVisibleWindows(12); }
        catch (Exception ex) when (ex is not OperationCanceledException) { RecordSnapshotFailure("CaptureVisibleWindows", ex); }
        if (fg != null && fg.Hwnd != 0)
        {
            try { uiaSummary = provider.CaptureUiaSummary(fg.Hwnd, maxNodes: 100, timeoutMs: 250); }
            catch (Exception ex) when (ex is not OperationCanceledException) { RecordSnapshotFailure("CaptureUiaSummary", ex); }
        }
        try
        {
            string banner = $"{macro.Name} · {run.Status}";
            pngBytes = provider.CaptureAnnotatedPng(fg, banner);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { RecordSnapshotFailure("CaptureAnnotatedPng", ex); }

        FailureWindowInfo? safeFg = fg == null ? null : fg with
        {
            Title = MacroTrace.Safe(fg.Title),
            ClassName = MacroTrace.Safe(fg.ClassName),
            ProcessName = MacroTrace.Safe(fg.ProcessName),
            ExecutablePath = MacroTrace.Safe(fg.ExecutablePath)
        };
        IReadOnlyList<FailureVisibleWindow> safeVisible = visible.Count == 0
            ? visible
            : visible.Select(v => v with
            {
                Title = MacroTrace.Safe(v.Title),
                ClassName = MacroTrace.Safe(v.ClassName),
                ProcessName = MacroTrace.Safe(v.ProcessName)
            }).ToArray();
        string safeMacroName = MacroTrace.Safe(macro.Name);
        string safeRunMessage = MacroTrace.Safe(run.Message);

        List<string> hints = AnalyzeHints(macro, run, safeFg, safeVisible, selfElevatedOverride)
            .Select(MacroTrace.Safe)
            .ToList();
        if (snapshotWarnings.Count > 0) hints.AddRange(snapshotWarnings.Select(MacroTrace.Safe));
        string primaryHint = hints.FirstOrDefault() ?? safeRunMessage;

        string? safeUiaSummary = string.IsNullOrWhiteSpace(uiaSummary) ? null : MacroTrace.Safe(uiaSummary);
        bool hasUia = !string.IsNullOrWhiteSpace(safeUiaSummary);
        if (hasUia)
            File.WriteAllText(Path.Combine(bundleDir, "uia_summary.txt"), safeUiaSummary!, new UTF8Encoding(false));

        bool hasPng = pngBytes is { Length: > 0 };
        if (hasPng)
            File.WriteAllBytes(Path.Combine(bundleDir, "screen.png"), pngBytes!);

        var reportObj = new
        {
            capturedUtc = nowUtc.ToString("O", CultureInfo.InvariantCulture),
            capturedLocal = nowLocal.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            macro = new
            {
                id = macro.Id,
                name = safeMacroName,
                technology = macro.Target.Technology.ToString(),
                targetExe = MacroTrace.Safe(macro.Target.Windows?.ExecutablePath ?? ""),
                targetClass = MacroTrace.Safe(macro.Target.Windows?.ClassName ?? "")
            },
            trigger = trigger.ToString(),
            triggerDetail = new
            {
                kind = trigger.Kind.ToString(),
                region = trigger.Region,
                count = trigger.Count,
                fingers = trigger.Fingers,
                direction = trigger.Direction.ToString(),
                edge = trigger.Edge.ToString(),
                gestureId = trigger.GestureId
            },
            run = new
            {
                status = run.Status.ToString(),
                message = safeRunMessage,
                identityMismatch = run.IdentityMismatch.ToString(),
                steps = run.Steps.Select(s => new
                {
                    number = s.Number,
                    status = s.Status.ToString(),
                    message = MacroTrace.Safe(s.Message),
                    sent = s.Sent
                }).ToArray()
            },
            foreground = safeFg,
            visibleWindows = safeVisible,
            diagnosticHints = hints,
            primaryHint,
            hasScreenshot = hasPng,
            hasUiaSummary = hasUia
        };

        File.WriteAllText(
            Path.Combine(bundleDir, "report.json"),
            JsonSerializer.Serialize(reportObj, JsonOpts),
            new UTF8Encoding(false));

        PruneOldBundles(rootFolder, maxRetained);

        return new FailureBundleSummary(
            FolderName: folderName,
            FolderPath: bundleDir,
            CapturedLocal: nowLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            MacroId: macro.Id,
            MacroName: safeMacroName,
            Trigger: trigger.ToString(),
            Status: run.Status.ToString(),
            Message: safeRunMessage,
            PrimaryHint: primaryHint,
            HasScreenshot: hasPng,
            HasUiaSummary: hasUia);
    }

    public static void CaptureInBackground(AutomationMacroDefinition macro, TriggerRef trigger, AutomationRunResult run)
    {
        if (!IsFailureStatus(run.Status) || Program.PreviewOnly || string.IsNullOrWhiteSpace(MacroTrace.Folder)) return;
        if (Interlocked.CompareExchange(ref _activeBackgroundCaptures, 1, 0) != 0)
        {
            MacroTrace.Limited("diagnostics", "failure.bundle.busy", "Önceki hata paketi kaydı sürdüğü için yenisi atlandı.");
            return;
        }
        string root = RootFolder;

        _ = Task.Run(() =>
        {
            try
            {
                var summary = CaptureCore(root, macro, trigger, run, new NativeFailureSnapshotProvider());
                if (summary != null)
                {
                    MacroTrace.Warn("diagnostics", "failure.bundle", "Hata paketi kaydedildi: " + summary.PrimaryHint,
                        new { folder = summary.FolderName, macro = summary.MacroId, status = summary.Status });
                }
            }
            catch (Exception ex)
            {
                MacroTrace.Warn("diagnostics", "failure.bundle.error", "Hata paketi kaydedilemedi: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _activeBackgroundCaptures, 0);
            }
        });
    }

    public static FailureBundleSummary[] ListRecent(string? rootFolder = null, int limit = 8)
    {
        string root = string.IsNullOrWhiteSpace(rootFolder) ? RootFolder : rootFolder;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return Array.Empty<FailureBundleSummary>();

        var dirs = Directory.GetDirectories(root)
            .Select(d => new DirectoryInfo(d))
            .OrderByDescending(d => d.Name, StringComparer.Ordinal)
            .Take(Math.Max(1, limit * 2))
            .ToArray();

        var list = new List<FailureBundleSummary>(Math.Min(limit, dirs.Length));
        foreach (var dir in dirs)
        {
            if (list.Count >= limit) break;
            string reportPath = Path.Combine(dir.FullName, "report.json");
            if (!File.Exists(reportPath)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(reportPath, Encoding.UTF8));
                var r = doc.RootElement;
                string captured = r.TryGetProperty("capturedLocal", out var cl) ? (cl.GetString() ?? dir.Name) : dir.Name;
                string macroId = r.TryGetProperty("macro", out var m) && m.TryGetProperty("id", out var mid) ? (mid.GetString() ?? "") : "";
                string macroName = r.TryGetProperty("macro", out var m2) && m2.TryGetProperty("name", out var mnm) ? (mnm.GetString() ?? macroId) : "";
                string triggerStr = r.TryGetProperty("trigger", out var tr) ? (tr.GetString() ?? "") : "";
                string status = r.TryGetProperty("run", out var rn) && rn.TryGetProperty("status", out var st) ? (st.GetString() ?? "Failed") : "Failed";
                string msg = r.TryGetProperty("run", out var rn2) && rn2.TryGetProperty("message", out var mg) ? (mg.GetString() ?? "") : "";
                string hint = r.TryGetProperty("primaryHint", out var ph) ? (ph.GetString() ?? msg) : msg;
                bool hasPng = File.Exists(Path.Combine(dir.FullName, "screen.png"));
                bool hasUia = File.Exists(Path.Combine(dir.FullName, "uia_summary.txt"));

                list.Add(new FailureBundleSummary(
                    dir.Name,
                    dir.FullName,
                    captured.Length > 19 ? captured[..19] : captured,
                    macroId,
                    macroName,
                    triggerStr,
                    status,
                    msg,
                    hint,
                    hasPng,
                    hasUia));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MacroTrace.Limited("diagnostics", "failure.bundle-read-error", "Hata paketi raporu okunamadı.", new { folder = dir.Name }, ex);
            }
        }
        return list.ToArray();
    }

    public static int PrintLastFailuresCli(int limit = 5)
    {
        var items = ListRecent(limit: limit);
        if (items.Length == 0)
        {
            Console.WriteLine($"Henüz kaydedilmiş hata paketi yok ({RootFolder}).");
            return 0;
        }

        Console.WriteLine($"Son {items.Length} hata paketi ({RootFolder}):");
        foreach (var item in items)
        {
            Console.WriteLine("--------------------------------------------------");
            Console.WriteLine($"Zaman : {item.CapturedLocal}");
            Console.WriteLine($"Makro : {item.MacroName} ({item.MacroId}) | {item.Trigger} | {item.Status}");
            Console.WriteLine($"İpucu : {item.PrimaryHint}");
            if (!string.IsNullOrWhiteSpace(item.Message))
                Console.WriteLine($"Sonuç : {item.Message}");
            Console.WriteLine($"Klasör: {item.FolderPath} [PNG={(item.HasScreenshot ? "var" : "yok")}, UIA={(item.HasUiaSummary ? "var" : "yok")}]");
        }
        return 0;
    }

    private static void PruneOldBundles(string rootFolder, int maxRetained)
    {
        if (maxRetained < 1 || !Directory.Exists(rootFolder)) return;
        try
        {
            var dirs = Directory.GetDirectories(rootFolder)
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                .ToArray();
            for (int i = maxRetained; i < dirs.Length; i++)
            {
                try { Directory.Delete(dirs[i], recursive: true); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Limited("diagnostics", "failure.bundle-prune-item", "Eski hata paketi silinemedi.", new { folder = Path.GetFileName(dirs[i]) }, ex);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("diagnostics", "failure.bundle-prune-error", "Eski hata paketleri taranamadı.", error: ex);
        }
    }

    private static string SanitizeSegment(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "makro";
        var sb = new StringBuilder(Math.Min(40, raw.Length));
        foreach (char ch in raw)
        {
            if (sb.Length >= 40) break;
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_') sb.Append(ch);
            else sb.Append('_');
        }
        return sb.Length == 0 ? "makro" : sb.ToString();
    }
}

internal sealed class NativeFailureSnapshotProvider : IFailureSnapshotProvider
{
    private const int DwmwaCloaked = 14;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationClass = 20;

    public FailureWindowInfo? CaptureForeground()
    {
        IntPtr hwnd = Win32SharedNative.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;

        string title = ReadWindowText(hwnd);
        string cls = ReadClassName(hwnd);
        uint threadId = Win32SharedNative.GetWindowThreadProcessId(hwnd, out uint pidUint);
        int pid = unchecked((int)pidUint);
        string procName = "";
        string exePath = "";
        try
        {
            using var p = Process.GetProcessById(pid);
            procName = p.ProcessName;
            try { exePath = p.MainModule?.FileName ?? ""; } catch { }
        }
        catch { }

        Win32SharedNative.GetWindowRect(hwnd, out Win32SharedNative.RectNative rc);
        bool minimized = Win32SharedNative.IsIconic(hwnd);
        bool hung = IsHungAppWindow(hwnd);
        int cloaked = 0;
        try
        {
            _ = Win32SharedNative.DwmGetWindowAttribute(hwnd, DwmwaCloaked, out uint cloakedUint, sizeof(uint));
            cloaked = unchecked((int)cloakedUint);
        }
        catch { }
        bool elevated = IsPidElevated(pid);

        long guiFocus = 0, guiActive = 0, guiCaret = 0;
        if (threadId != 0)
        {
            var gui = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
            if (GetGUIThreadInfo(threadId, ref gui))
            {
                guiFocus = gui.hwndFocus.ToInt64();
                guiActive = gui.hwndActive.ToInt64();
                guiCaret = gui.hwndCaret.ToInt64();
            }
        }

        return new FailureWindowInfo(
            hwnd.ToInt64(), title, cls, pid, procName, exePath,
            rc.Left, rc.Top, Math.Max(0, rc.Right - rc.Left), Math.Max(0, rc.Bottom - rc.Top),
            minimized, hung, cloaked, elevated, guiFocus, guiActive, guiCaret);
    }

    public IReadOnlyList<FailureVisibleWindow> CaptureVisibleWindows(int maxCount)
    {
        var list = new List<FailureVisibleWindow>(maxCount);
        EnumWindows((hwnd, _) =>
        {
            if (list.Count >= maxCount) return false;
            if (!Win32SharedNative.IsWindowVisible(hwnd)) return true;

            int cloaked = 0;
            try
            {
                _ = Win32SharedNative.DwmGetWindowAttribute(hwnd, DwmwaCloaked, out uint cloakedUint, sizeof(uint));
                cloaked = unchecked((int)cloakedUint);
            }
            catch { }
            if (cloaked != 0) return true;

            string title = ReadWindowText(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            Win32SharedNative.GetWindowRect(hwnd, out Win32SharedNative.RectNative rc);
            int w = Math.Max(0, rc.Right - rc.Left);
            int h = Math.Max(0, rc.Bottom - rc.Top);
            if (w <= 0 || h <= 0) return true;

            Win32SharedNative.GetWindowThreadProcessId(hwnd, out uint pidUint);
            int pid = unchecked((int)pidUint);
            string proc = "";
            try { using var p = Process.GetProcessById(pid); proc = p.ProcessName; } catch { }

            list.Add(new FailureVisibleWindow(
                hwnd.ToInt64(), title, ReadClassName(hwnd), proc,
                rc.Left, rc.Top, w, h, Win32SharedNative.IsIconic(hwnd)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static int _uiaSummaryActive;

    public string? CaptureUiaSummary(long hwnd, int maxNodes, int timeoutMs)
    {
        if (hwnd == 0 || IsHungAppWindow(new IntPtr(hwnd))) return null;
        if (Interlocked.CompareExchange(ref _uiaSummaryActive, 1, 0) != 0) return null;
        var task = Task.Factory.StartNew<string?>(() =>
        {
            try
            {
                using var automation = new UIA3Automation
                {
                    ConnectionTimeout = TimeSpan.FromMilliseconds(100),
                    TransactionTimeout = TimeSpan.FromMilliseconds(100)
                };
                var root = automation.FromHandle(new IntPtr(hwnd));
                if (root == null) return null;

                var walker = automation.TreeWalkerFactory.GetControlViewWalker();
                var sb = new StringBuilder(2048);
                var sw = Stopwatch.StartNew();
                int count = 0;

                void Walk(AutomationElement? el, int depth)
                {
                    if (el == null || count >= maxNodes || depth > 2 || sw.ElapsedMilliseconds >= timeoutMs) return;
                    count++;
                    string ct = "", name = "", aid = "", bounds = "";
                    bool enabled = true, offscreen = false;
                    try { ct = el.Properties.ControlType.ValueOrDefault.ToString(); } catch { }
                    try { name = (el.Properties.Name.ValueOrDefault ?? "").Replace('\r', ' ').Replace('\n', ' '); } catch { }
                    try { aid = el.Properties.AutomationId.ValueOrDefault ?? ""; } catch { }
                    try
                    {
                        var r = el.Properties.BoundingRectangle.ValueOrDefault;
                        bounds = $"[{(int)r.X},{(int)r.Y},{(int)r.Width}x{(int)r.Height}]";
                    }
                    catch { }
                    try { enabled = el.Properties.IsEnabled.ValueOrDefault; } catch { }
                    try { offscreen = el.Properties.IsOffscreen.ValueOrDefault; } catch { }

                    name = MacroTrace.Safe(name);
                    aid = MacroTrace.Safe(aid);
                    if (name.Length > 60) name = name[..60] + "…";
                    sb.Append(' ', depth * 2)
                      .Append(ct)
                      .Append(" | \"").Append(name).Append('"');
                    if (!string.IsNullOrEmpty(aid)) sb.Append(" | #").Append(aid);
                    if (!string.IsNullOrEmpty(bounds)) sb.Append(' ').Append(bounds);
                    if (!enabled) sb.Append(" [disabled]");
                    if (offscreen) sb.Append(" [offscreen]");
                    sb.AppendLine();

                    if (depth < 2 && count < maxNodes && sw.ElapsedMilliseconds < timeoutMs)
                    {
                        AutomationElement? child = null;
                        try { child = walker.GetFirstChild(el); } catch { }
                        while (child != null && count < maxNodes && sw.ElapsedMilliseconds < timeoutMs)
                        {
                            Walk(child, depth + 1);
                            try { child = walker.GetNextSibling(child); } catch { child = null; }
                        }
                    }
                }

                Walk(root, 0);
                return sb.Length > 0 ? sb.ToString() : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MacroTrace.Limited("diagnostics", "failure.uia-summary-error", "UIA özeti alınamadı.", new { hwnd }, ex);
                return null;
            }
            finally
            {
                Interlocked.Exchange(ref _uiaSummaryActive, 0);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        return task.Wait(Math.Max(50, timeoutMs)) && task.IsCompletedSuccessfully ? task.Result : null;
    }

    public byte[]? CaptureAnnotatedPng(FailureWindowInfo? fg, string bannerText)
    {
        Rectangle screenBounds = fg != null && fg.Hwnd != 0
            ? Screen.FromHandle(new IntPtr(fg.Hwnd)).Bounds
            : (Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 720));

        Rectangle capRect = screenBounds;
        bool hasFgRect = fg != null && !fg.IsMinimized && fg.Width > 8 && fg.Height > 8;
        if (hasFgRect)
        {
            var expanded = new Rectangle(fg!.X - 40, fg.Y - 40, fg.Width + 80, fg.Height + 80);
            expanded.Intersect(screenBounds);
            if (expanded.Width >= 120 && expanded.Height >= 90)
                capRect = expanded;
        }

        using var rawBmp = new Bitmap(capRect.Width, capRect.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(rawBmp))
        {
            g.CopyFromScreen(capRect.Location, Point.Empty, capRect.Size, CopyPixelOperation.SourceCopy);
        }

        float scale = rawBmp.Width > 1280 ? 1280f / rawBmp.Width : 1f;
        int outW = Math.Max(1, (int)MathF.Round(rawBmp.Width * scale));
        int outH = Math.Max(1, (int)MathF.Round(rawBmp.Height * scale));

        using var outBmp = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(outBmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(rawBmp, 0, 0, outW, outH);

            if (hasFgRect)
            {
                float rx = (fg!.X - capRect.X) * scale;
                float ry = (fg.Y - capRect.Y) * scale;
                float rw = Math.Max(4f, fg.Width * scale);
                float rh = Math.Max(4f, fg.Height * scale);
                using var pen = new Pen(Color.FromArgb(230, 232, 93, 93), 2f);
                g.DrawRectangle(pen, rx, ry, rw - 1f, rh - 1f);
            }

            if (!string.IsNullOrWhiteSpace(bannerText))
            {
                using var font = new Font("Segoe UI", 9f, FontStyle.Bold);
                var size = TextRenderer.MeasureText(bannerText, font);
                var pill = new Rectangle(8, 8, Math.Min(outW - 16, size.Width + 14), size.Height + 6);
                using var bg = new SolidBrush(Color.FromArgb(215, 22, 24, 28));
                using var fgBrush = new SolidBrush(Color.White);
                g.FillRectangle(bg, pill);
                g.DrawString(bannerText, font, fgBrush, pill.X + 7, pill.Y + 3);
            }
        }

        using var ms = new MemoryStream();
        outBmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static string ReadWindowText(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        _ = Win32SharedNative.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        _ = Win32SharedNative.GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static bool IsPidElevated(int pid)
    {
        if (pid <= 0) return false;
        IntPtr hProc = Win32SharedNative.OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (hProc == IntPtr.Zero) return false;
        try
        {
            if (!OpenProcessToken(hProc, TokenQuery, out IntPtr hTok)) return false;
            try
            {
                int size = Marshal.SizeOf<int>();
                IntPtr ptr = Marshal.AllocHGlobal(size);
                try
                {
                    if (GetTokenInformation(hTok, TokenElevationClass, ptr, size, out _))
                        return Marshal.ReadInt32(ptr) != 0;
                    return false;
                }
                finally { Marshal.FreeHGlobal(ptr); }
            }
            finally { Win32SharedNative.CloseHandle(hTok); }
        }
        finally { Win32SharedNative.CloseHandle(hProc); }
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public Win32SharedNative.RectNative rcCaret;
    }

    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int len, out int retLen);
}
