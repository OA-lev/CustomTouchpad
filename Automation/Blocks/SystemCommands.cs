using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

public sealed record SystemCommandParam(string Name, string Title, string Kind /* "text" | "int" | "app" | "choice" */, bool Required, IReadOnlyList<string>? Choices = null, int Min = 0, int Max = 100);

public sealed record SystemCommandInfo(string Id, string Category, string Title, string Description, IReadOnlyList<SystemCommandParam> Params);

public sealed record SystemCommandCall(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("args")] Dictionary<string, string> Args)
{
    private static readonly Regex IdRegex = new(@"^[a-zA-Z0-9._-]+$", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static bool TryParse(string? json, out SystemCommandCall call, out string error)
    {
        call = null!;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "JSON text cannot be empty.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "JSON root must be an object.";
                return false;
            }

            string? id = null;
            if (doc.RootElement.TryGetProperty("id", out var idProp) || doc.RootElement.TryGetProperty("Id", out idProp))
            {
                if (idProp.ValueKind == JsonValueKind.String)
                    id = idProp.GetString();
            }

            if (string.IsNullOrEmpty(id) || id.Length > 128 || !IdRegex.IsMatch(id))
            {
                error = "Invalid command ID (1-128 chars, [a-zA-Z0-9._-]).";
                return false;
            }

            var args = new Dictionary<string, string>(StringComparer.Ordinal);
            if (doc.RootElement.TryGetProperty("args", out var argsProp) || doc.RootElement.TryGetProperty("Args", out argsProp))
            {
                if (argsProp.ValueKind == JsonValueKind.Null)
                {
                    // empty args
                }
                else if (argsProp.ValueKind == JsonValueKind.Object)
                {
                    int count = 0;
                    foreach (var prop in argsProp.EnumerateObject())
                    {
                        count++;
                        if (count > 16)
                        {
                            error = "At most 16 parameters are allowed.";
                            return false;
                        }
                        if (prop.Value.ValueKind != JsonValueKind.String)
                        {
                            error = $"Parameter '{prop.Name}' must be a string.";
                            return false;
                        }
                        string val = prop.Value.GetString() ?? "";
                        if (val.Length > (MacroLocalCommands.IsLocal(id) ? 100000 : 1024))
                        {
                            error = $"Parameter '{prop.Name}' exceeds the allowed text length.";
                            return false;
                        }
                        args[prop.Name] = val;
                    }
                }
                else
                {
                    error = "Parameters must be an object.";
                    return false;
                }
            }

            call = new SystemCommandCall(id, args);
            error = "";
            return true;
        }
        catch (JsonException ex)
        {
            error = "Invalid JSON format: " + ex.Message;
            return false;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}

public interface ISystemCommandProvider
{
    IReadOnlyList<SystemCommandInfo> Commands { get; }
    Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token);
}

public static class SystemCommandRegistry
{
    private static readonly object Sync = new();
    private static readonly List<ISystemCommandProvider> Providers = new();

    public static void Register(ISystemCommandProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (Sync)
        {
            var existingIds = MacroLocalCommands.Commands.Concat(Providers.SelectMany(p => p.Commands)).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var providerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cmd in provider.Commands)
            {
                if (!providerIds.Add(cmd.Id) || existingIds.Contains(cmd.Id))
                    throw new InvalidOperationException($"Command ID '{cmd.Id}' is already registered.");
            }
            Providers.Add(provider);
        }
    }

    public static IReadOnlyList<SystemCommandInfo> Commands
    {
        get
        {
            lock (Sync)
            {
                return MacroLocalCommands.Commands.Concat(Providers.SelectMany(p => p.Commands))
                    .OrderBy(c => c.Category, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }
    }

    public static SystemCommandInfo? Find(string id)
    {
        lock (Sync)
        {
            return MacroLocalCommands.Commands.Concat(Providers.SelectMany(p => p.Commands))
                .FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static string? Validate(SystemCommandCall call)
    {
        if (call == null) return "Command call cannot be null.";
        var info = Find(call.Id);
        if (info == null) return $"Unknown system command: {call.Id}";

        foreach (var p in info.Params)
        {
            string? val = null;
            bool hasArg = call.Args != null && call.Args.TryGetValue(p.Name, out val) && val != null;
            if (p.Required && (!hasArg || string.IsNullOrEmpty(val)))
            {
                return $"Parameter '{p.Title}' ({p.Name}) is required.";
            }

            if (hasArg && !string.IsNullOrEmpty(val))
            {
                if (p.Kind == "int")
                {
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intVal) || intVal < p.Min || intVal > p.Max)
                    {
                        return $"Parameter '{p.Title}' ({p.Name}) must be an integer between {p.Min} and {p.Max}.";
                    }
                }
                else if (p.Kind == "choice")
                {
                    string effectiveVal = string.Equals(call.Id, "overlay.show", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(p.Name, "size", StringComparison.OrdinalIgnoreCase)
                        ? MacroBlock5B.NormalizeOverlaySize(val)
                        : val;
                    if (p.Choices != null && !p.Choices.Contains(effectiveVal, StringComparer.OrdinalIgnoreCase))
                    {
                        return $"Parameter '{p.Title}' ({p.Name}) must be one of the allowed options.";
                    }
                }
            }
        }
        return MacroFileSystem.Validation(call) ?? MacroBlock4B.Validation(call) ?? MacroBlock5.Validation(call) ?? MacroBlock5B.Validation(call) ?? MacroBlock5C.Validation(call);
    }

    public static async Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token)
    {
        string? error = Validate(call);
        if (error != null)
            return new AutomationActionResult(AutomationStatus.Unsupported, error);

        ISystemCommandProvider? targetProvider;
        lock (Sync)
        {
            targetProvider = Providers.FirstOrDefault(p => p.Commands.Any(c => string.Equals(c.Id, call.Id, StringComparison.OrdinalIgnoreCase)));
        }

        if (targetProvider == null)
            return new AutomationActionResult(AutomationStatus.Unsupported, $"Unknown system command: {call.Id}");

        try
        {
            token.ThrowIfCancellationRequested();
            return await targetProvider.ExecuteAsync(call, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            MacroTrace.Error("driver", "system-provider", "System command provider failed.", new { commandId = call.Id }, ex);
            return new AutomationActionResult(AutomationStatus.Failed, "System command failed: " + ex.Message);
        }
    }

    internal static void ClearForTest()
    {
        lock (Sync)
        {
            Providers.Clear();
        }
    }
}
