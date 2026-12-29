using System.Text.Json;

namespace CustomTouchpad;

// Only rescue-owned fields merge; the editor remains authoritative for all other fields.
internal static class WindowsMacroMerge
{
    internal static WindowsMacroDefinition Merge(WindowsMacroDefinition? baseline, WindowsMacroDefinition? current, WindowsMacroDefinition draft)
    {
        var result = WindowsMacroStore.Clone(draft);
        if (baseline == null) return result;
        if (baseline.Id != draft.Id || current == null || current.Id != draft.Id)
            throw new IOException("Düzenlenen makro silindi veya kimliği değişti; kayıt iptal edildi.");
        static string Key(WindowsExtraWindow value) => JsonSerializer.Serialize(value);
        var original = baseline.ExtraWindows.Select(Key).ToHashSet(StringComparer.Ordinal);
        var live = current.ExtraWindows.Select(Key).ToHashSet(StringComparer.Ordinal);
        // A deletion of a base entry on either side survives. Additions from either side are retained.
        result.ExtraWindows = draft.ExtraWindows.Where(e => !original.Contains(Key(e)) || live.Contains(Key(e)))
            .Select(AutomationMapping.Copy).ToList();
        var included = result.ExtraWindows.Select(Key).ToHashSet(StringComparer.Ordinal);
        foreach (var extra in current.ExtraWindows)
            if (!original.Contains(Key(extra)) && included.Add(Key(extra))) result.ExtraWindows.Add(AutomationMapping.Copy(extra));
        if (baseline.Target.Aumid == null && result.Target.Aumid == null && current.Target.Aumid != null)
            result.Target = WindowsPackageIdentity.Migrate(result.Target, current.Target);
        result.SuppressWindowRescue = draft.SuppressWindowRescue != baseline.SuppressWindowRescue
            ? draft.SuppressWindowRescue : current.SuppressWindowRescue;
        return result;
    }
}
