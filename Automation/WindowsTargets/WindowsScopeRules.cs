using System.Globalization;

namespace CustomTouchpad;

internal static class WindowsScopeRules
{
    internal static bool RequiresTitle(WindowsWindowTarget recorded, WindowsWindowSelection selection)
    {
        if (selection.Scope != WindowsWindowScope.OnlyListed) return false;
        bool web = selection.Selectors.Any(s => s.Web);
        if (!web && selection.Selectors.Any(s => s.SelectedTabs.Count > 0)) return false;
        string exe = recorded.Rediscovery.ExecutableName;
        return !web || !new[] { "msedge.exe", "chrome.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe" }
            .Contains(exe, StringComparer.OrdinalIgnoreCase);
    }

    internal static void Validate(WindowsWindowScope scope, IReadOnlyList<WindowsExtraWindow>? extras)
    {
        if (!Enum.IsDefined(scope) || extras == null || extras.Count > 16)
            throw new InvalidDataException("Pencere kapsamı geçersiz veya ek pencere sayısı 16 sınırını aşıyor.");
        bool Text(string? value, int max) => value != null && value.Length <= max && !value.Contains('\0');
        foreach (var extra in extras) {
            if (extra == null || !WindowsSelectorMatching.ValidWebDocument(extra.WebDocument) || !Text(extra.Title, 2048) || !DateTimeOffset.TryParseExact(extra.AddedAt,
                new[] { "O", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                || extra.SelectedTabs == null || extra.SelectedTabs.Count > 32 || extra.SelectedTabs.Any(part => part == null
                    || !Text(part.AutomationId, 1024) || !Text(part.ControlType, 80) || !Text(part.ClassName, 256) || !Text(part.Name, 2048)))
                throw new InvalidDataException("Ek pencere başlığı, ISO tarihi veya sekme parçaları geçersiz.");
        }
    }

    internal static bool SameApplication(WindowsWindowTarget recorded, WindowsWindowTarget selected)
    {
        string? package = WindowsPackageIdentity.Id(recorded), other = WindowsPackageIdentity.Id(selected);
        if (WindowsPackageIdentity.Legacy(recorded)) {
            bool Recipe(WindowsWindowTarget a, WindowsWindowTarget b) =>
                a.Rediscovery.ExecutableName.Equals(b.Rediscovery.ExecutableName, StringComparison.OrdinalIgnoreCase)
                && a.Rediscovery.InstallationRoot.Equals(b.Rediscovery.InstallationRoot, StringComparison.OrdinalIgnoreCase)
                && WindowsSelectorMatching.ClassMatches(a.ClassName, b.ClassName);
            if (!Recipe(recorded, selected)) return false;
            if (recorded.HostedContent is not { } content) return selected.HostedContent == null && !WindowsWindowDiscovery.Hosted(recorded);
            if (selected.HostedContent is not { } live) return false;
            // A shared frame exe is insufficient: the content recipe must also match.
            return Recipe(recorded with { ExecutablePath = content.ExecutablePath, ClassName = content.RootClassName },
                selected with { ExecutablePath = live.ExecutablePath, ClassName = live.RootClassName })
                && (!WindowsPackageIdentity.Valid(content.ApplicationIdentity) || !WindowsPackageIdentity.Valid(live.ApplicationIdentity)
                    || content.ApplicationIdentity == live.ApplicationIdentity);
        }
        // Older non-hosted records have no AUMID. Their already verified executable recipe remains valid.
        if (package == null && !WindowsWindowDiscovery.Hosted(recorded) && !WindowsWindowDiscovery.Hosted(selected))
            return WindowsWindowDiscovery.Matches(recorded.Rediscovery, selected);
        if (package != null || other != null) return package != null && package == other
            && WindowsSelectorMatching.ClassMatches(recorded.ClassName, selected.ClassName)
            && (recorded.HostedContent == null ? selected.HostedContent == null
                : selected.HostedContent?.RootClassName == recorded.HostedContent.RootClassName);
        return !WindowsWindowDiscovery.Hosted(recorded) && WindowsWindowDiscovery.Matches(recorded.Rediscovery, selected);
    }

    internal static WindowsExtraWindow Capture(WindowsWindowTarget recorded, WindowsInspection inspection)
    {
        if (!SameApplication(recorded, inspection.Target))
            throw new InvalidOperationException("Aynı uygulamanın penceresini seçin; exe, kurulum kökü ve sınıf ailesi eşleşmeli.");
        if (!inspection.Complete) throw new InvalidOperationException("Pencerenin seçili sekmeleri tam okunamadı; eklenmedi.");
        // The root selector records the entire window's selected tab context, including menus outside tab containers.
        var root = inspection.Elements.SingleOrDefault(e => e.Depth == 0 && e.ControlType == "Window" && e.Selector.ScopeIsMain);
        if (root == null) throw new InvalidOperationException("Pencere kökü ve sekme bağlamı okunamadı; eklenmedi.");
        var extra = new WindowsExtraWindow(inspection.Target.Title, AutomationMapping.Copy(root.Selector.SelectedTabs), DateTimeOffset.Now.ToString("O"));
        // The shallowest web Document is the page; nested Documents are frames, not extra windows.
        var documents = inspection.Elements.Where(e => e.Selector.Web && e.ControlType == "Document").ToArray();
        if (documents.Length > 0) {
            int depth = documents.Min(e => e.Depth);
            var pages = documents.Where(e => e.Depth == depth).Select(e => e.Selector.WebDocument).Distinct().ToArray();
            if (pages.Length != 1 || string.IsNullOrEmpty(pages[0])) throw new InvalidOperationException("Web belgesinin kimliği tekil olarak okunamadı; eklenmedi.");
            extra = extra with { WebDocument = pages[0] };
        }
        Validate(WindowsWindowScope.OnlyListed, new[] { extra });
        return extra;
    }
}
