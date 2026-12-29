using System.Drawing;

namespace CustomTouchpad;

public enum WindowsLocateStatus { Found, Absent, Ambiguous, Unknown, Failed, Busy, Cancelled }
public sealed record WindowsLocateItem(Rectangle Bounds, string ControlType, string Name);
public sealed record WindowsLocateResult(WindowsLocateStatus Status, int Count, string Message, IReadOnlyList<WindowsLocateItem> Items)
{
    public bool Minimized { get; init; }
}

// No execution dependencies: one observation, no waiting or action/focus/launch policy.
internal static class WindowsLocate
{
    internal const string MenuHint = "Öğe şu an ekranda yok. Bir menünün içindeyse önce menüyü açan adımı çalıştırın ya da menüyü açıp yeniden deneyin.";
    internal static bool MenuScoped(WindowsElementSelector selector)
    {
        bool Menu(string type, string cls) => type is "MenuItem" or "Menu" or "MenuBar"
            || cls.Contains("Popup", StringComparison.OrdinalIgnoreCase) || cls.Contains("Menu", StringComparison.OrdinalIgnoreCase) || cls == "#32768";
        return !selector.ScopeIsMain || Menu(selector.ControlType, selector.ScopeClassName)
            || Menu(selector.ControlType, selector.ClassName) || selector.Ancestors.Any(a => Menu(a.ControlType, a.ClassName));
    }
    internal static bool HasElement(WindowsMacroStep? step) => step != null && step.Kind is not
        (WindowsStepKind.Delay or WindowsStepKind.FocusWindow or WindowsStepKind.WaitForNewWindow or WindowsStepKind.SystemCommand
        or WindowsStepKind.AcceptDialog or WindowsStepKind.DismissDialog);
    internal static WindowsWindowTarget Target(WindowsMacroDefinition source, int index)
    {
        if (index < 0 || index >= source.Steps.Count || !HasElement(source.Steps[index]))
            throw new WindowsOperationException("Bu adımın aranacak öğesi yok.");
        return WindowsCalibration.Section(source, index)?.NewWindow ?? source.Target;
    }
    internal static WindowsLocateResult Result(int count, IReadOnlyList<WindowsLocateItem> items, bool minimized = false,
        IReadOnlyList<string>? differences = null)
    {
        if (count == 0) return new(WindowsLocateStatus.Absent, 0, "Bulunamadı. " + MenuHint +
            (differences?.Count > 0 ? " Uyuşmayan alanlar: " + string.Join(", ", differences) + "." : ""), items);
        if (count > 1) return new(WindowsLocateStatus.Ambiguous, count,
            $"{count} öğe eşleşiyor; seçici belirsiz, makro bu adımda durur." + (minimized ? " Pencere simge durumunda; gösterilemiyor." : ""), items) { Minimized = minimized };
        var item = items.Single();
        return new(WindowsLocateStatus.Found, 1, minimized ? "Bulundu; pencere simge durumunda olduğu için gösterilemiyor."
            : $"Bulundu: 1 öğe • {item.ControlType} • {item.Name}", items) { Minimized = minimized };
    }
    internal static WindowsLocateResult Observe(WindowsInspection inspection, WindowsElementSelector selector)
    {
        var strict = new List<(WindowsElementInfo Item, WindowsElementSelector Actual)>();
        var core = new List<(WindowsElementInfo Item, WindowsElementSelector Actual)>();
        foreach (var e in inspection.Elements)
        {
            bool isStrict = WindowsSelectorMatching.Element(selector, e.Selector);
            bool isCore = isStrict || WindowsSelectorMatching.CoreElement(selector, e.Selector);
            if (!isCore) continue;
            core.Add((e, e.Selector));
            if (isStrict) strict.Add((e, e.Selector));
        }
        var matches = WindowsSelectorMatching.SelectByFunnel(selector, strict, core, out _);
        if (!inspection.Complete || matches.Any(e => e.Selector.RuntimeId.Length == 0))
            return Failure(WindowsLocateStatus.Unknown, "Gözlem tamamlanamadı; öğenin varlığı veya tekilliği doğrulanamadı.");
        return Result(matches.Count, matches.Take(8).Select(e => new WindowsLocateItem(e.Bounds, e.ControlType, e.Name)).ToArray());
    }
    internal static WindowsLocateResult Failure(WindowsLocateStatus status, string message) => new(status, 0, message, Array.Empty<WindowsLocateItem>());
}
