#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

internal static class MacroBlock6C
{
    internal static readonly string[] FileInfoFields =
    {
        "var_mi",
        "boyut_mb",
        "dosya_adi",
        "uzanti",
        "klasor"
    };

    internal static readonly string[] WhileConditionKinds =
    {
        "equals",
        "contains",
        "empty",
        "notEmpty",
        "greater",
        "less",
        "fileExists",
        "foregroundApp",
        "imageVisible"
    };

    internal static readonly SystemCommandInfo[] Commands =
    {
        new(
            "web.openUrl",
            "Web",
            "Open web URL",
            "Opens an http or https URL in the default or chosen browser.",
            new[]
            {
                new SystemCommandParam("url", "Web URL", "text", true),
                new SystemCommandParam("browser", "Browser (blank for default)", "text", false)
            }),
        new(
            "file.readText",
            "Files",
            "Read text from file",
            "Reads the contents of a UTF-8 text file (max 1 MB).",
            new[]
            {
                new SystemCommandParam("path", "File", "path", true),
                new SystemCommandParam("fallback", "Default if missing", "text", false)
            }),
        new(
            "folder.create",
            "Files",
            "Create folder",
            "Creates a folder along with any missing parent folders.",
            new[]
            {
                new SystemCommandParam("path", "Folder path", "folder", true)
            }),
        new(
            "file.info",
            "Files",
            "Read file or path info",
            "Reads existence, size (MB), file name, extension, or parent folder.",
            new[]
            {
                new SystemCommandParam("path", "Path", "path", true),
                new SystemCommandParam("field", "Info field", "choice", true, FileInfoFields)
            }),
        new(
            "screen.pickRegionOcr",
            "Screen & Vision",
            "Read text from quick region",
            "Lets you draw a screen rectangle on demand and reads text with Windows OCR.",
            new[]
            {
                new SystemCommandParam("profile", "Reading profile", "choice", true, ScreenOcrReader.Profiles),
                new SystemCommandParam("fallback", "Default if unreadable", "text", false),
                new SystemCommandParam("language", "OCR language", "choice", false, ScreenOcrReader.Languages)
            }),
        new(
            "flow.while",
            "Flow",
            "Repeat while condition holds",
            "Repeats the inner steps as long as the condition stays true (with a safety round cap).",
            new[]
            {
                new SystemCommandParam("conditionKind", "Condition type", "choice", true, WhileConditionKinds),
                new SystemCommandParam("value", "Variable name", "text", false),
                new SystemCommandParam("arg", "Compare / path / target", "text", false),
                new SystemCommandParam("maxRounds", "Max rounds (1–500)", "int", false, null, 1, 500)
            }),
        new(
            "flow.endWhile",
            "Flow",
            "End while loop",
            "Closes an open 'Repeat while condition holds' block.",
            Array.Empty<SystemCommandParam>()),
        new(
            "flow.break",
            "Flow",
            "Break out of loop",
            "Exits the enclosing loop immediately and continues after it.",
            Array.Empty<SystemCommandParam>()),
        new(
            "flow.continue",
            "Flow",
            "Skip to next iteration",
            "Skips the remaining steps of the current round and continues to the next.",
            Array.Empty<SystemCommandParam>())
    };

    /// <summary>Test hook to supply an OCR region without opening the screen picker UI.</summary>
    internal static Func<CancellationToken, Task<(bool Cancelled, CapturedFrame? Crop)>>? PickRegionOverride { get; set; }

    internal static bool Handles(string id) =>
        id is "web.openUrl" or "file.readText" or "folder.create" or "file.info"
            or "screen.pickRegionOcr" or "flow.while" or "flow.endWhile" or "flow.break" or "flow.continue";

    internal static string? OutputPrefix(string id) => id switch
    {
        "file.readText" => "metin",
        "folder.create" => "klasor",
        "file.info" => "bilgi",
        "screen.pickRegionOcr" => "metin",
        _ => null
    };

    internal static bool IsWhileBegin(AutomationStep step) =>
        step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var c, out _) && c.Id == "flow.while";
    internal static bool IsWhileEnd(AutomationStep step) =>
        step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var c, out _) && c.Id == "flow.endWhile";
    internal static bool IsBreak(AutomationStep step) =>
        step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var c, out _) && c.Id == "flow.break";
    internal static bool IsContinue(AutomationStep step) =>
        step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var c, out _) && c.Id == "flow.continue";

    internal static bool IsWhileBegin(WindowsMacroStep step) =>
        step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var c, out _) && c.Id == "flow.while";
    internal static bool IsWhileEnd(WindowsMacroStep step) =>
        step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var c, out _) && c.Id == "flow.endWhile";

    internal static bool ConditionUsesValue(string kind) =>
        kind is "empty" or "notEmpty" or "contains" or "equals" or "greater" or "less";

    internal static MacroCondition ParseWhileCondition(SystemCommandCall call)
    {
        string kind = call.Args.GetValueOrDefault("conditionKind", "equals").Trim();
        if (kind.Length == 0) kind = "equals";
        string value = call.Args.GetValueOrDefault("value", "").Trim();
        string arg = call.Args.GetValueOrDefault("arg", "");
        return new MacroCondition(kind, value, arg, true);
    }

    internal static int ParseMaxRounds(SystemCommandCall call)
    {
        string raw = call.Args.GetValueOrDefault("maxRounds", "50").Trim();
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)
            ? Math.Clamp(r, 1, 500)
            : 50;
    }

    internal static async Task<(string Text, bool UsedFallback)> ReadTextWithFallbackAsync(
        string fullPath,
        string fallback,
        CancellationToken token,
        Func<string, Encoding, CancellationToken, Task<string>>? reader = null)
    {
        var readFn = reader ?? File.ReadAllTextAsync;
        try
        {
            string content = await readFn(fullPath, Encoding.UTF8, token).ConfigureAwait(false);
            return (content, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !string.IsNullOrEmpty(fallback))
        {
            return (fallback, true);
        }
    }

    internal static async Task<AutomationActionResult> Execute(
        AutomationStep step,
        SystemCommandCall call,
        MacroValues values,
        IMacroLocalHost host,
        Action suspend,
        Action restart,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string A(string key) => call.Args.GetValueOrDefault(key, "");

        switch (call.Id)
        {
            case "web.openUrl":
            {
                string rawUrl = A("url").Trim();
                if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)
                    || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    throw new InvalidDataException("Enter a valid http:// or https:// URL.");

                string browser = A("browser").Trim();
                if (browser.Length == 0)
                {
                    if (host is IMacroWebHost web)
                        web.OpenUrl(uri.AbsoluteUri);
                    else
                        using (Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })) { }
                }
                else
                {
                    bool allowedShort = browser.ToLowerInvariant() is
                        "msedge" or "msedge.exe" or
                        "chrome" or "chrome.exe" or
                        "firefox" or "firefox.exe" or
                        "brave" or "brave.exe" or
                        "opera" or "opera.exe" or
                        "vivaldi" or "vivaldi.exe";
                    bool allowedPath = Path.IsPathFullyQualified(browser)
                        && Path.GetExtension(browser).Equals(".exe", StringComparison.OrdinalIgnoreCase);
                    if (!allowedShort && !allowedPath)
                        throw new InvalidDataException("Browser must be a supported browser name or a full .exe path.");
                    using var p = Process.Start(new ProcessStartInfo(browser, uri.AbsoluteUri) { UseShellExecute = true });
                }
                return new AutomationActionResult(AutomationStatus.Verified, "URL opened.", true);
            }

            case "file.readText":
            {
                if (string.IsNullOrEmpty(step.Output))
                    throw new InvalidDataException("Output variable name is missing.");
                string full = MacroFileSystem.FullPath(A("path"));
                string fallback = A("fallback");
                if (!File.Exists(full))
                {
                    if (!string.IsNullOrEmpty(fallback))
                    {
                        values.Set(step.Output, fallback);
                        return new AutomationActionResult(AutomationStatus.Verified, "File not found; fallback value used.") { Value = fallback };
                    }
                    throw new InvalidDataException("File not found: " + full);
                }
                var info = new FileInfo(full);
                if (info.Length > 1024 * 1024)
                    throw new InvalidDataException("File exceeds the 1 MB limit.");
                var (text, usedFallback) = await ReadTextWithFallbackAsync(full, fallback, token).ConfigureAwait(false);
                values.Set(step.Output, text);
                return new AutomationActionResult(
                    AutomationStatus.Verified,
                    usedFallback ? "Could not read file; fallback value used." : $"File read ({text.Length} chars).") { Value = text };
            }

            case "folder.create":
            {
                if (string.IsNullOrEmpty(step.Output))
                    throw new InvalidDataException("Output variable name is missing.");
                string full = MacroFileSystem.FullPath(A("path"));
                MacroFileSystem.WriteAllowed(full);
                Directory.CreateDirectory(full);
                values.Set(step.Output, full);
                return new AutomationActionResult(AutomationStatus.Verified, "Folder ready: " + full, true) { Value = full };
            }

            case "file.info":
            {
                if (string.IsNullOrEmpty(step.Output))
                    throw new InvalidDataException("Output variable name is missing.");
                string full = MacroFileSystem.FullPath(A("path"));
                string field = A("field").Trim();
                if (field.Length == 0) field = "var_mi";
                string result = field switch
                {
                    "var_mi" => File.Exists(full) || Directory.Exists(full) ? "evet" : "hayır",
                    "boyut_mb" => File.Exists(full)
                        ? (new FileInfo(full).Length / (1024.0 * 1024.0)).ToString("0.###", CultureInfo.GetCultureInfo("tr-TR"))
                        : "0",
                    "dosya_adi" => Path.GetFileName(full),
                    "uzanti" => Path.GetExtension(full),
                    "klasor" => Path.GetDirectoryName(full) ?? "",
                    _ => throw new InvalidDataException("Unsupported file info field: " + field)
                };
                values.Set(step.Output, result);
                return new AutomationActionResult(AutomationStatus.Verified, $"File info read ({field}): {result}") { Value = result };
            }

            case "screen.pickRegionOcr":
            {
                if (string.IsNullOrEmpty(step.Output))
                    throw new InvalidDataException("Output variable name is missing.");
                string profile = A("profile").Trim();
                if (profile.Length == 0) profile = ScreenOcrReader.ProfileGeneral;
                string fallback = A("fallback");
                string? language = ScreenOcrReader.NormalizeLanguageTag(A("language"));

                suspend();
                try
                {
                    (bool cancelled, CapturedFrame? crop) picked;
                    if (PickRegionOverride != null)
                    {
                        picked = await PickRegionOverride(token).ConfigureAwait(false);
                    }
                    else
                    {
                        var frame = ImageMacroEngine.Current.CaptureProvider.CaptureVirtualDesktop();
                        picked = await PickRegionWithOverlayAsync(frame, token).ConfigureAwait(false);
                    }

                    if (picked.cancelled)
                        return new AutomationActionResult(AutomationStatus.Stopped, "stopped intentionally: region selection canceled");

                    string raw = picked.crop == null ? "" : ScreenOcrReader.ReadSingleFrame(picked.crop, profile, token, language);
                    var (normalized, ok) = ScreenOcrReader.ApplyProfile(raw, profile);
                    if (ok && normalized.Length > 0)
                    {
                        values.Set(step.Output, normalized);
                        return new AutomationActionResult(AutomationStatus.Verified, "Text read from region: " + normalized) { Value = normalized };
                    }
                    if (!string.IsNullOrEmpty(fallback))
                    {
                        values.Set(step.Output, fallback);
                        return new AutomationActionResult(AutomationStatus.Verified, "Could not read text; fallback value used.") { Value = fallback };
                    }
                    throw new InvalidDataException("Could not read text from the selected region.");
                }
                finally
                {
                    restart();
                }
            }

            case "flow.while":
            case "flow.endWhile":
            case "flow.break":
            case "flow.continue":
                throw new InvalidDataException($"Flow command cannot run directly: {call.Id}");

            default:
                throw new InvalidDataException("Unknown macro command: " + call.Id);
        }
    }

    private static Task<(bool Cancelled, CapturedFrame? Crop)> PickRegionWithOverlayAsync(CapturedFrame frame, CancellationToken token)
    {
        var ui = Program.Tuval;
        if (ui == null || ui.IsDisposed || !ui.IsHandleCreated)
            throw new InvalidOperationException("UI is not ready.");

        var done = new TaskCompletionSource<(bool, CapturedFrame?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.BeginInvoke(new Action(() =>
        {
            try
            {
                if (token.IsCancellationRequested) { done.TrySetResult((true, null)); return; }
                using var overlay = new FreezeCaptureOverlayForm(frame, "OCR Region");
                using var reg = token.Register(() => { if (overlay.IsHandleCreated) overlay.BeginInvoke(new Action(overlay.Close)); });
                if (overlay.ShowDialog(ui) != DialogResult.OK || overlay.Result == null)
                {
                    done.TrySetResult((true, null));
                    return;
                }
                var rect = overlay.Result.LocalButtonRect;
                var crop = rect.Width >= 4 && rect.Height >= 4 ? frame.Crop(rect) : null;
                done.TrySetResult((false, crop));
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        }));
        return done.Task;
    }
}
