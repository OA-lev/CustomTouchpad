using System.Text.Json;
using System.Text.Json.Nodes;

namespace CustomTouchpad;

public enum ExecutionPolicy { ForegroundForbidden, ForegroundAllowedExplicitly }

internal static class ExecutionPolicies
{
    internal static void Validate(ExecutionPolicy policy, IEnumerable<WindowsStepKind>? steps)
    {
        if (!Enum.IsDefined(policy)) throw new InvalidDataException("Invalid foreground policy.");
        if (policy == ExecutionPolicy.ForegroundForbidden && steps?.Any(k => k is WindowsStepKind.FocusWindow or WindowsStepKind.FocusElement or WindowsStepKind.SendShortcut or WindowsStepKind.TypeText or WindowsStepKind.ReplaceSelection or WindowsStepKind.ReadSelection or WindowsStepKind.PointClick or WindowsStepKind.PointDrag or WindowsStepKind.ContextMenu) == true)
            throw new InvalidDataException("Foreground forbidden: FocusWindow / foreground steps require explicit permission on the macro.");
    }
}

// Only this read boundary understands the removed Trigger member. New macro objects never own a trigger.
internal static class MacroFormat
{
    internal static byte[] Read(byte[] bytes, int currentVersion, out Dictionary<string, string> triggers, bool stringEnums = false)
    {
        triggers = new(StringComparer.Ordinal);
        var root = JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("Macro document must be an object.");
        int version = root["Version"]?.GetValue<int>() ?? throw new InvalidDataException("Macro version is missing.");
        if (version >= currentVersion) return bytes; // strict serializer rejects Trigger in the new format
        if (root["Macros"] is not JsonArray macros) throw new InvalidDataException("Macro list is missing.");
        foreach (var node in macros)
        {
            if (node is not JsonObject macro) throw new InvalidDataException("Macro entry is missing.");
            string id = macro["Id"]?.GetValue<string>() ?? throw new InvalidDataException("Macro ID is missing.");
            if (macro.Remove("Trigger", out var trigger))
            {
                string value = trigger?.GetValue<string>() ?? throw new InvalidDataException("Legacy trigger cannot be null.");
                if (value.Length > 128) throw new InvalidDataException("Legacy trigger is too long.");
                if (value.Length > 0 && !triggers.TryAdd(id, value)) throw new InvalidDataException("Duplicate legacy macro ID.");
            }
            // An existing explicit FocusWindow step is already the user's expression of permission.
            if (!macro.ContainsKey("ExecutionPolicy") && macro["Steps"] is JsonArray steps
                && steps.Any(s => stringEnums ? s?["Kind"]?.ToString() == "FocusWindow" : s?["Kind"]?.ToString() == ((int)WindowsStepKind.FocusWindow).ToString()))
                macro["ExecutionPolicy"] = stringEnums ? JsonValue.Create(nameof(ExecutionPolicy.ForegroundAllowedExplicitly))
                    : JsonValue.Create((int)ExecutionPolicy.ForegroundAllowedExplicitly);
        }
        return JsonSerializer.SerializeToUtf8Bytes(root);
    }
}
