namespace CustomTouchpad;

// Read-only evidence is tied to both the captured live window and the exact selected element.
public sealed record WindowsRecordCheck(WindowsWindowTarget Target, WindowsElementSelector Selector, bool Unique, string Message);

internal static class WindowsRecording
{
    internal const string MenuClosed = "Menü seçim sırasında kapandı; menüyü yeniden açıp AltGr'yi basılı tutarak tıklayın.";

    internal static void CheckMenuPreview(WindowsInspection? preview, WindowsInspection current, System.Drawing.Point point)
    {
        var expected = preview?.PointElement;
        var selected = current.PointElement;
        if (expected == null || !expected.Bounds.Contains(point) || !WindowsLocate.MenuScoped(expected.Selector)) return;
        bool same = WindowsDraft.SameTarget(preview!.Target, current.Target) && selected != null
            && expected.Selector.RuntimeId.Length > 0 && expected.Selector.RuntimeId == selected.Selector.RuntimeId;
        if (same) return;
        // A background element must never replace the popup evidence, even when
        // the async hover scan completed after the menu had already disappeared.
        MacroTrace.Warn("pick", "menu-preview.rejected", MenuClosed, new {
            reason = "menu-disappeared-or-changed", expected = expected.Selector.RuntimeId,
            actual = selected?.Selector.RuntimeId, sameWindow = WindowsDraft.SameTarget(preview.Target, current.Target) });
        throw new InvalidOperationException(MenuClosed);
    }

    internal static string? IdentityError(WindowsElementSelector selector) =>
        selector.UnifiedTarget is { Mode: UnifiedTargetMode.ContainerScopedVisual or UnifiedTargetMode.WindowRelativeFallback, VisualMicroTemplate: not null, TemplatePngBytes.Length: > 0 }
        ? null
        : selector.Web
        && (string.IsNullOrWhiteSpace(selector.AutomationId) || WindowsSelectorMatching.UnstableWebId(selector.AutomationId))
        && string.IsNullOrWhiteSpace(selector.Name)
        && !(selector.SiblingOrdinal is > 0 && selector.WebAnchors is { Count: > 0 } && selector.WebAnchors.Any(WindowsSelectorMatching.MeaningfulWebAnchor))
        ? "Bu öğenin adı veya kalıcı kimliği yok; çalıştırmada bulunamaz. Adı olan bir üst öğeyi seçin." : null;

    internal static WindowsRecordCheck Match(WindowsWindowTarget target, WindowsElementSelector selected,
        IEnumerable<WindowsElementSelector> candidates, bool complete)
    {
        string? reason = IdentityError(selected);
        var matches = candidates.Where(c => WindowsSelectorMatching.Element(selected, c)).ToArray();
        bool unique = reason == null && complete && matches.Length == 1 && matches[0].RuntimeId.Length > 0
            && matches[0].RuntimeId == selected.RuntimeId;
        return new(target, selected, unique, reason ?? (!complete ? "Uygulama ağacı eksik; öğenin tekilliği doğrulanamadı, adım eklenmedi."
            : matches.Length > 1 ? "Seçici birden fazla öğeyle eşleşiyor; adım eklenmedi. Daha ayırt edici bir öğe seçin."
            : !unique ? "Seçilen öğe aynı kuralla yeniden bulunamadı; adım eklenmedi." : "Öğe çalıştırma kurallarıyla tekil olarak doğrulandı."));
    }

    internal static void Require(WindowsWindowTarget target, WindowsElementInfo element)
    {
        string? reason = IdentityError(element.Selector);
        var check = element.RecordCheck;
        if (reason == null && check is { Unique: true } && WindowsDraft.SameTarget(target, check.Target)
            && check.Target.ClassName == target.ClassName && check.Selector == element.Selector) return;
        reason ??= check?.Message ?? "Öğe çalıştırma kurallarıyla doğrulanmadı; adım eklenmedi. Öğeyi uygulamadan yeniden seçin.";
        throw MacroTrace.Failure(new InvalidOperationException(reason), "editor", "record.refused");
    }
}
