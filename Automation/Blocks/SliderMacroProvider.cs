#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

/// <summary>
/// Kayıtlı uygulama çubuğunu / kaydırıcısını belirli yüzdeye getiren veya artıran/azaltan sistem komutu (slider.set).
/// </summary>
public sealed class SliderMacroProvider : ISystemCommandProvider
{
    private readonly Func<SliderTargetStore> _storeFactory;
    private readonly Func<SliderExecutionEngine> _engineFactory;

    public SliderMacroProvider(
        Func<SliderTargetStore>? storeFactory = null,
        Func<SliderExecutionEngine>? engineFactory = null)
    {
        _storeFactory = storeFactory ?? SliderTargetStore.DefaultStore;
        _engineFactory = engineFactory ?? (() => SliderExecutionEngine.Current);
    }

    public IReadOnlyList<SystemCommandInfo> Commands { get; } = new[]
    {
        new SystemCommandInfo(
            "slider.set",
            "Screen & Vision",
            "Set slider",
            "Sets a saved app slider to a percentage or adjusts it up or down.",
            new[]
            {
                new SystemCommandParam("sliderId", "Slider target", "text", true),
                new SystemCommandParam("mode", "Action", "choice", true, new[] { "Yüzdeye getir", "Artır / azalt" }),
                new SystemCommandParam("value", "Value (%)", "text", true),
                new SystemCommandParam("restoreCursor", "Restore cursor afterwards", "choice", false, new[] { "Evet", "Hayır" }),
                new SystemCommandParam("allowBlindFallback", "Use window position if anchor is missing", "choice", false, new[] { "Hayır", "Evet" })
            })
    };

    public async Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token)
    {
        if (!string.Equals(call.Id, "slider.set", StringComparison.Ordinal))
            return new AutomationActionResult(AutomationStatus.Unsupported, $"Unknown slider command: {call.Id}");

        var args = call.Args;
        args.TryGetValue("sliderId", out string? sliderId);
        if (string.IsNullOrWhiteSpace(sliderId))
            return new AutomationActionResult(AutomationStatus.Failed, "No slider target selected.");

        var spec = _storeFactory().Get(sliderId.Trim());
        if (spec == null)
            return new AutomationActionResult(AutomationStatus.Failed, $"Saved slider not found: {sliderId}");

        args.TryGetValue("mode", out string? modeRaw);
        bool isRelative = (modeRaw ?? "").Trim().StartsWith("Artır", StringComparison.OrdinalIgnoreCase);
        SliderActionMode mode = isRelative ? SliderActionMode.AdjustRelative : SliderActionMode.SetAbsolute;

        args.TryGetValue("value", out string? valRaw);
        if (!TryParsePercent(valRaw, out double val))
            return new AutomationActionResult(AutomationStatus.Failed, $"Invalid percentage value: '{valRaw}'. Example: 50 or +10 / -10.");

        args.TryGetValue("restoreCursor", out string? restoreRaw);
        bool restoreCursor = !string.Equals((restoreRaw ?? "Evet").Trim(), "Hayır", StringComparison.OrdinalIgnoreCase);

        args.TryGetValue("allowBlindFallback", out string? blindRaw);
        bool allowBlind = string.Equals((blindRaw ?? "Hayır").Trim(), "Evet", StringComparison.OrdinalIgnoreCase);

        var result = await _engineFactory().ExecuteAsync(spec, mode, val, restoreCursor, allowBlind, token).ConfigureAwait(false);
        return new AutomationActionResult(
            result.Success ? AutomationStatus.Verified : AutomationStatus.Failed,
            result.Message,
            result.UsedPhysicalInput);
    }

    internal static bool TryParsePercent(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string cleaned = raw.Trim().TrimEnd('%').Trim();
        if (double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value))
            return true;
        if (double.TryParse(cleaned, NumberStyles.Float, new CultureInfo("tr-TR"), out value) && double.IsFinite(value))
            return true;
        return false;
    }
}
