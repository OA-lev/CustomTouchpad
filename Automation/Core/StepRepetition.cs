namespace CustomTouchpad;

internal static class StepRepetition
{
    internal const string Once = "Bu işlem bir kez yapılır; tekrar kapalı";
    private static bool Toggle(string text) => SystemCommandCall.TryParse(text, out var c, out _) && (c.Id.Contains("Mute", StringComparison.OrdinalIgnoreCase) || c.Id is "media.playPause" or "media.stop");
    internal static bool CommandAllowed(string text) => SystemCommandCall.TryParse(text, out var c, out _) && (c.Id == "audio.micMute" && c.Args.GetValueOrDefault("state", "sessiz") != "değiştir" || c.Id is "window.state" or "var.set" or "var.add" or "math.eval" or "audio.setSystemVolume" or "audio.setAppVolume" or "display.externalBrightness" or "media.next" or "media.previous" or "notify.show" or "audio.setOutputDevice" or "file.appendText" or "clipboard.setText" || c.Id.StartsWith("text.", StringComparison.Ordinal));
    internal const string Refused = "Bu adım tekrarlanınca geri alınır; tekrar kapalı";
    internal static bool Allowed(WindowsStepKind kind, WindowsRepeatable repeatable) =>
        kind is WindowsStepKind.Delay
        || kind is WindowsStepKind.InvokeElement or WindowsStepKind.AppendText && repeatable == WindowsRepeatable.Yes;
    internal static string? Error(WindowsStepKind kind, WindowsRepeatable repeatable, int repeat, string? text = null) =>
        repeat < 0 ? "Tekrar sayısı negatif olamaz." : repeat > 1 && !(kind == WindowsStepKind.SystemCommand && text != null ? CommandAllowed(text) : Allowed(kind, repeatable)) ? (WindowsVisual.Kind(kind) || kind == WindowsStepKind.ContextMenu ? Once : kind == WindowsStepKind.SystemCommand && text != null && !Toggle(text) ? Once : Refused) : null;
    internal static void Validate(WindowsStepKind kind, WindowsRepeatable repeatable, int repeat, string? text = null)
    {
        if (Error(kind, repeatable, repeat, text) is { } error) throw new InvalidDataException(error);
    }
}
