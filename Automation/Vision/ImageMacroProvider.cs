namespace CustomTouchpad;

/// <summary>
/// Görsel tabanlı buton tıklama (image.click) ve bekleme (image.wait) sistem komut sağlayıcısı.
/// </summary>
public sealed class ImageMacroProvider : ISystemCommandProvider
{
    private readonly Func<ImageMacroEngine> _engineFactory;

    public ImageMacroProvider(Func<ImageMacroEngine>? engineFactory = null)
    {
        _engineFactory = engineFactory ?? (() => ImageMacroEngine.Current);
    }

    public IReadOnlyList<SystemCommandInfo> Commands { get; } = new[]
    {
        new SystemCommandInfo(
            "image.click",
            "Screen & Vision",
            "Find and click image",
            "Finds a saved image template across 2 stable frames and clicks it.",
            new[]
            {
                new SystemCommandParam("templateId", "Screen target", "text", true),
                new SystemCommandParam("button", "Click type", "choice", true, new[] { "Sol", "Sağ", "Çift" }),
                new SystemCommandParam("timeoutMs", "Timeout (ms)", "int", false, null, 200, 30000),
                new SystemCommandParam("ifNotFound", "If not found", "choice", false, new[] { "hata ver", "atla" }),
                new SystemCommandParam("recovery", "Recovery", "choice", false, new[] { "Otomatik (büyüt + kaydır)", "Sadece pencereyi büyüt", "Kapalı" })
            }),
        new SystemCommandInfo(
            "input.scroll",
            "Screen & Vision",
            "Scroll page",
            "Scrolls the target window using the mouse wheel when it is not covered.",
            new[]
            {
                new SystemCommandParam("direction", "Direction", "choice", true, new[] { "Aşağı", "Yukarı", "Sola", "Sağa" }),
                new SystemCommandParam("amount", "Scroll steps", "int", true, null, 1, 50),
                new SystemCommandParam("delayMs", "Delay between steps (ms)", "int", false, null, 0, 1000)
            }),
        new SystemCommandInfo(
            "mouse.hover",
            "Screen & Vision",
            "Hover mouse over",
            "Moves the pointer to the target center or matched image without clicking to reveal hover controls.",
            new[]
            {
                new SystemCommandParam("templateId", "Screen target", "text", true),
                new SystemCommandParam("mode", "Targeting", "choice", true, new[] { "Hedef konumu (bölge merkezi)", "Görseli bul ve üzerine gel" }),
                new SystemCommandParam("restoreCursor", "Restore cursor afterwards", "choice", false, new[] { "Hayır", "Evet" }),
                new SystemCommandParam("timeoutMs", "Timeout (ms)", "int", false, null, 200, 30000)
            }),
        new SystemCommandInfo(
            "image.wait",
            "Screen & Vision",
            "Wait for image",
            "Waits until the saved image template appears or disappears on screen.",
            new[]
            {
                new SystemCommandParam("templateId", "Screen target", "text", true),
                new SystemCommandParam("mode", "Wait mode", "choice", true, new[] { "Görünene kadar", "Kaybolana kadar" }),
                new SystemCommandParam("timeoutMs", "Timeout (s or ms)", "text", false),
                new SystemCommandParam("recovery", "Recovery", "choice", false, new[] { "Kapalı", "Sadece pencereyi büyüt", "Otomatik (büyüt + kaydır)" })
            })
    };

    internal static bool TryParseWaitTimeoutMs(string? raw, out int ms, out string error)
    {
        ms = 0;
        error = "";
        string trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0)
        {
            error = "Timeout is empty.";
            return false;
        }

        bool ok;
        if (trimmed.StartsWith("s:", StringComparison.OrdinalIgnoreCase))
        {
            ok = MacroDelay.TryParseMilliseconds(trimmed, out ms, out error);
        }
        else if (trimmed.EndsWith("ms", StringComparison.OrdinalIgnoreCase))
        {
            string num = trimmed[..^2].Trim();
            if (int.TryParse(num, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ms)
                && ms >= 0 && ms <= MacroDelay.MaxMilliseconds)
            {
                ok = true;
            }
            else
            {
                ms = 0;
                error = "Invalid timeout (0–86400000 ms).";
                ok = false;
            }
        }
        else if (trimmed.EndsWith("sn", StringComparison.OrdinalIgnoreCase))
        {
            string expr = trimmed[..^2].Trim();
            ok = MacroDelay.TryParseMilliseconds("s:" + expr, out ms, out error);
        }
        else if (trimmed.EndsWith("s", StringComparison.OrdinalIgnoreCase))
        {
            string expr = trimmed[..^1].Trim();
            ok = MacroDelay.TryParseMilliseconds("s:" + expr, out ms, out error);
        }
        else if (trimmed.IndexOfAny(new[] { '+', '-', '*', '/', '(', ')', '.', ',' }) >= 0)
        {
            ok = MacroDelay.TryParseMilliseconds("s:" + trimmed, out ms, out error);
        }
        else
        {
            ok = MacroDelay.TryParseMilliseconds(trimmed, out ms, out error);
        }

        if (!ok) return false;
        ms = Math.Clamp(ms, 200, 3_600_000);
        return true;
    }

    public async Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(call);
        var engine = _engineFactory();
        string templateId = call.Args.GetValueOrDefault("templateId", "").Trim();
        string rawTimeout = call.Args.GetValueOrDefault("timeoutMs", "").Trim();
        int timeoutMs = 5000;
        if (rawTimeout.Length > 0)
        {
            if (call.Id == "image.wait")
            {
                if (!TryParseWaitTimeoutMs(rawTimeout, out int parsedWait, out string waitErr))
                    return new AutomationActionResult(AutomationStatus.Unsupported, waitErr);
                timeoutMs = parsedWait;
            }
            else if (int.TryParse(rawTimeout, out int parsed))
            {
                timeoutMs = Math.Clamp(parsed, 200, 30000);
            }
        }

        switch (call.Id)
        {
            case "image.click":
            {
                string button = call.Args.GetValueOrDefault("button", "Sol");
                string ifNotFound = call.Args.GetValueOrDefault("ifNotFound", "hata ver");
                string recovery = call.Args.GetValueOrDefault("recovery", "Sadece pencereyi büyüt");
                var clickResult = await engine.ClickImageAsync(templateId, button, timeoutMs, token, recoveryMode: recovery).ConfigureAwait(false);
                if (clickResult.Status == AutomationStatus.Verified)
                    return clickResult with { Value = "evet" };
                if (ifNotFound.Equals("atla", StringComparison.OrdinalIgnoreCase))
                    return new AutomationActionResult(AutomationStatus.Verified, "Image not found; skipped.") { Value = "hayır" };
                return clickResult;
            }
            case "input.scroll":
            {
                string direction = call.Args.GetValueOrDefault("direction", "Aşağı");
                int amount = int.TryParse(call.Args.GetValueOrDefault("amount", "5"), out int a) ? a : 5;
                int delayMs = int.TryParse(call.Args.GetValueOrDefault("delayMs", "80"), out int d) ? d : 80;
                return await engine.ScrollActiveWindowAsync(direction, amount, delayMs, token).ConfigureAwait(false);
            }
            case "mouse.hover":
            {
                string mode = call.Args.GetValueOrDefault("mode", "Hedef konumu (bölge merkezi)");
                bool findVisually = mode.Contains("Görseli", StringComparison.OrdinalIgnoreCase);
                bool restoreCursor = call.Args.GetValueOrDefault("restoreCursor", "Hayır")
                    .Equals("Evet", StringComparison.OrdinalIgnoreCase);
                return await engine.HoverImageAsync(templateId, findVisually, jigglePx: 5, restoreCursor, timeoutMs, token).ConfigureAwait(false);
            }
            case "image.wait":
            {
                string mode = call.Args.GetValueOrDefault("mode", "Görünene kadar");
                bool waitUntilGone = mode.Contains("Kaybolana", StringComparison.OrdinalIgnoreCase);
                string recovery = call.Args.GetValueOrDefault("recovery", "Kapalı");
                var (satisfied, last) = !waitUntilGone && !recovery.Equals("Kapalı", StringComparison.OrdinalIgnoreCase)
                    ? await engine.FindWithRecoveryAsync(
                        templateId,
                        timeoutMs,
                        stableFramesRequired: 2,
                        recoveryMode: recovery,
                        token: token).ConfigureAwait(false)
                    : await engine.WaitForImageAsync(
                        templateId,
                        waitUntilGone,
                        timeoutMs,
                        stableFramesRequired: 2,
                        token: token).ConfigureAwait(false);

                return satisfied
                    ? new AutomationActionResult(AutomationStatus.Verified, last.Reason)
                    : new AutomationActionResult(AutomationStatus.Failed, last.Reason);
            }
            default:
                return new AutomationActionResult(AutomationStatus.Unsupported, $"Unknown image command: {call.Id}");
        }
    }
}
