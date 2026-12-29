using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CustomTouchpad;

public enum TriggerKind { Gesture, RegionTap, RegionClick, EdgeSwipe, MultiTap, MultiSwipe, MultiHold, RegionHold, CornerTap, RegionFlick, MultiPinch, MultiSpread, CornerPull, TipTap, EdgeTap, EdgeHold }
public enum RegionButton { Left, Right }
public enum TouchpadEdge { Left, Bottom, Right, Top }
public enum SwipeDirection { Up, Down, Left, Right }

// A discriminated, validated value. Unused members must remain at their defaults.
public sealed record TriggerRef(TriggerKind Kind, string GestureId = "", int Region = 0, int Count = 0,
    RegionButton Button = RegionButton.Left, TouchpadEdge Edge = TouchpadEdge.Left, SwipeDirection Direction = SwipeDirection.Up,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Fingers = 0)
{
    public static TriggerRef Gesture(string id) => new(TriggerKind.Gesture, GestureId: id);
    public static TriggerRef Tap(int region, int count) => new(TriggerKind.RegionTap, Region: region, Count: count);
    public static TriggerRef Click(int region, RegionButton button) => new(TriggerKind.RegionClick, Region: region, Button: button);
    public static TriggerRef Swipe(TouchpadEdge edge, SwipeDirection direction) => new(TriggerKind.EdgeSwipe, Edge: edge, Direction: direction);
    public static TriggerRef MultiTap(int fingers, int count) => new(TriggerKind.MultiTap, Count: count, Fingers: fingers);
    public static TriggerRef MultiSwipe(int fingers, SwipeDirection direction) => new(TriggerKind.MultiSwipe, Direction: direction, Fingers: fingers);
    public static TriggerRef MultiHold(int fingers) => new(TriggerKind.MultiHold, Fingers: fingers);
    public static TriggerRef MultiPinch(int fingers) => new(TriggerKind.MultiPinch, Fingers: fingers);
    public static TriggerRef MultiSpread(int fingers) => new(TriggerKind.MultiSpread, Fingers: fingers);
    public static TriggerRef Hold(int region) => new(TriggerKind.RegionHold, Region: region);
    public static TriggerRef Corner(int corner) => new(TriggerKind.CornerTap, Region: corner);
    public static TriggerRef CornerPull(int corner) => new(TriggerKind.CornerPull, Region: corner);
    public static TriggerRef TipTap(SwipeDirection direction) => new(TriggerKind.TipTap, Direction: direction, Fingers: 2);
    public static TriggerRef EdgeTap(TouchpadEdge edge, int count = 1) => new(TriggerKind.EdgeTap, Edge: edge, Count: count);
    public static TriggerRef EdgeHold(TouchpadEdge edge) => new(TriggerKind.EdgeHold, Edge: edge);
    public static TriggerRef Flick(int region, SwipeDirection direction) => new(TriggerKind.RegionFlick, Region: region, Direction: direction);
    public override string ToString() => Kind switch {
        TriggerKind.Gesture => "Gesture • " + GestureId,
        TriggerKind.RegionTap => $"Region {Region} • {Count} tap",
        TriggerKind.RegionClick => $"Region {Region} • {Button} click",
        TriggerKind.MultiTap => $"{Fingers}-finger • {Count} tap",
        TriggerKind.MultiSwipe => $"{Fingers}-finger • swipe {(Direction switch { SwipeDirection.Up => "up", SwipeDirection.Down => "down", SwipeDirection.Left => "left", SwipeDirection.Right => "right", _ => Direction.ToString() })}",
        TriggerKind.MultiHold => $"{Fingers}-finger • hold",
        TriggerKind.MultiPinch => $"{Fingers}-finger • pinch",
        TriggerKind.MultiSpread => $"{Fingers}-finger • spread",
        TriggerKind.RegionHold => $"Region {Region} • hold",
        TriggerKind.CornerTap => $"{(Region switch { 1 => "Top-left", 2 => "Top-right", 3 => "Bottom-left", 4 => "Bottom-right", _ => Region.ToString() })} corner • tap",
        TriggerKind.CornerPull => $"{(Region switch { 1 => "Top-left", 2 => "Top-right", 3 => "Bottom-left", 4 => "Bottom-right", _ => Region.ToString() })} corner • diagonal pull",
        TriggerKind.TipTap => $"TipTap (1+1) • {(Direction == SwipeDirection.Left ? "left" : "right")} tap",
        TriggerKind.EdgeTap => $"{(Edge switch { TouchpadEdge.Left => "Left", TouchpadEdge.Bottom => "Bottom", TouchpadEdge.Right => "Right", TouchpadEdge.Top => "Top", _ => Edge.ToString() })} edge • {Count} tap",
        TriggerKind.EdgeHold => $"{(Edge switch { TouchpadEdge.Left => "Left", TouchpadEdge.Bottom => "Bottom", TouchpadEdge.Right => "Right", TouchpadEdge.Top => "Top", _ => Edge.ToString() })} edge • hold",
        TriggerKind.RegionFlick => $"Region {Region} • flick {(Direction switch { SwipeDirection.Up => "up", SwipeDirection.Down => "down", SwipeDirection.Left => "left", SwipeDirection.Right => "right", _ => Direction.ToString() })}",
        _ => $"{(Edge switch { TouchpadEdge.Left => "Left", TouchpadEdge.Bottom => "Bottom", TouchpadEdge.Right => "Right", TouchpadEdge.Top => "Top", _ => Edge.ToString() })} edge • {(Direction switch { SwipeDirection.Up => "up", SwipeDirection.Down => "down", SwipeDirection.Left => "left", SwipeDirection.Right => "right", _ => Direction.ToString() })}"
    };
    public bool IsValid => Kind switch {
        TriggerKind.Gesture => ProfileDocument.ValidId(GestureId) && Region == 0 && Count == 0 && Button == 0 && Edge == 0 && Direction == 0 && Fingers == 0,
        TriggerKind.RegionTap => GestureId == "" && Region is >= 1 and <= 6 && Count is >= 1 and <= 3 && Button == 0 && Edge == 0 && Direction == 0 && Fingers == 0,
        TriggerKind.RegionClick => GestureId == "" && Region is >= 1 and <= 6 && Count == 0 && Enum.IsDefined(Button) && Edge == 0 && Direction == 0 && Fingers == 0,
        TriggerKind.EdgeSwipe => GestureId == "" && Region == 0 && Count == 0 && Button == 0 && Fingers == 0 &&
            ((Edge == TouchpadEdge.Left || Edge == TouchpadEdge.Right) && Direction is SwipeDirection.Up or SwipeDirection.Down
             || (Edge is TouchpadEdge.Bottom or TouchpadEdge.Top) && Direction is SwipeDirection.Left or SwipeDirection.Right),
        TriggerKind.MultiTap => GestureId == "" && Region == 0 && Fingers is 3 or 4 && Count is 1 or 2 && Button == 0 && Edge == 0 && Direction == 0,
        TriggerKind.MultiSwipe => GestureId == "" && Region == 0 && Count == 0 && Fingers is 3 or 4 && Button == 0 && Edge == 0 && Enum.IsDefined(Direction),
        TriggerKind.MultiHold => GestureId == "" && Region == 0 && Count == 0 && Fingers is 3 or 4 && Button == 0 && Edge == 0 && Direction == 0,
        TriggerKind.MultiPinch or TriggerKind.MultiSpread => GestureId == "" && Region == 0 && Count == 0 && Fingers is >= 2 and <= 4 && Button == 0 && Edge == 0 && Direction == 0,
        TriggerKind.RegionHold => GestureId == "" && Region is >= 1 and <= 6 && Count == 0 && Button == 0 && Edge == 0 && Direction == 0 && Fingers == 0,
        TriggerKind.CornerTap or TriggerKind.CornerPull => GestureId == "" && Region is >= 1 and <= 4 && Count == 0 && Button == 0 && Edge == 0 && Direction == 0 && Fingers == 0,
        TriggerKind.TipTap => GestureId == "" && Region == 0 && Count == 0 && Button == 0 && Edge == 0 && Fingers == 2 && Direction is SwipeDirection.Left or SwipeDirection.Right,
        TriggerKind.EdgeTap => GestureId == "" && Region == 0 && Count is >= 1 and <= 3 && Button == RegionButton.Left && Direction == SwipeDirection.Up && Fingers == 0,
        TriggerKind.EdgeHold => GestureId == "" && Region == 0 && Count == 0 && Button == RegionButton.Left && Direction == SwipeDirection.Up && Fingers == 0 && Enum.IsDefined(Edge),
        TriggerKind.RegionFlick => GestureId == "" && Region is >= 1 and <= 6 && Count == 0 && Button == 0 && Edge == 0 && Fingers == 0 && Enum.IsDefined(Direction),
        _ => false
    };
}

public sealed record GestureDefinition(string Id, string Name);
public enum ContextKind { Global, ForegroundApplication, ForegroundApplicationClass }
public enum ApplicationIdentityKind { ExecutablePath, Aumid }
public sealed record ApplicationIdentity(ApplicationIdentityKind Kind, string Value)
{
    public bool IsValid => Enum.IsDefined(Kind) && !string.IsNullOrWhiteSpace(Value) && Value.Length <= 4096 && !Value.Contains('\0')
        && (Kind == ApplicationIdentityKind.Aumid ? Value.Contains('!') : Path.IsPathFullyQualified(Value));
    internal string Key => Kind + ":" + Value.ToUpperInvariant();
    public override string ToString() => Value;
}
public sealed record ContextCondition(ContextKind Kind = ContextKind.Global, ApplicationIdentity? Application = null, string ClassId = "")
{
    internal string Key => Kind == ContextKind.Global ? "global" : Kind == ContextKind.ForegroundApplication ? "app:" + Application?.Key : "class:" + ClassId;
    public override string ToString() => Kind == ContextKind.Global ? "Always" : Kind == ContextKind.ForegroundApplication ? "When app is in front: " + Application : "When app group is in front: " + ClassId;
}
// DEPRECATED / DEACTIVATED (legacy App Groups — kept only for backward compatibility with existing profiles and tests)
public sealed class ApplicationClass
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<ApplicationIdentity> Members { get; set; } = new();
}
// DEPRECATED / DEACTIVATED (legacy App Groups — kept only for backward compatibility with existing profiles and tests)
public sealed class MacroTemplate
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string ClassId { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> SuggestedSteps { get; set; } = new();
}
public sealed class MacroGroup
{
    public const string BuiltInControlsId = "builtin-controls";
    public const string SoundClipsId = "sound-clips";
    public const string WindowAppMacrosId = "window-app-macros";
    public const string SystemScriptMacrosId = "system-script-macros";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool Locked { get; set; }

    internal static List<MacroGroup> CreateDefaults() => new()
    {
        new MacroGroup { Id = BuiltInControlsId, Name = "Built-in Controls", Locked = true },
        new MacroGroup { Id = SoundClipsId, Name = "Sound Clips", Locked = false },
        new MacroGroup { Id = WindowAppMacrosId, Name = "Window & App Macros", Locked = false },
        new MacroGroup { Id = SystemScriptMacrosId, Name = "System & Script Macros", Locked = false }
    };
}
public sealed class BindingDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public TriggerRef TriggerRef { get; set; } = null!;
    public string MacroId { get; set; } = "";
    public ContextCondition ContextCondition { get; set; } = new();
    public int Priority { get; set; }
    public bool Enabled { get; set; } = true;
    public bool ReviewRequired { get; set; }
    public string ReviewReason { get; set; } = "";
    // Original spelling retained only as migration evidence, never interpreted during dispatch.
    public string MigrationTrigger { get; set; } = "";
}
public enum ProfileMacroKind { Windows, Electron, LegacyShortcut, System }

internal static class MacroKindMapping
{
    internal static ProfileMacroKind KindOf(AutomationTechnology t) => t switch {
        AutomationTechnology.Windows => ProfileMacroKind.Windows,
        AutomationTechnology.Electron => ProfileMacroKind.Electron,
        AutomationTechnology.System => ProfileMacroKind.System,
        _ => throw new ArgumentOutOfRangeException(nameof(t))
    };
}
public sealed record ProfileMacroReference(string Id, ProfileMacroKind Kind, string StoreId, string Name)
{
    public string LegacyTarget { get; init; } = "";
    public JsonElement? LegacyPayload { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContextCondition? DefaultCondition { get; init; }
}
public sealed record MigrationSource(string Path, string Hash, string BackupPath);
public sealed class ProfileDocument
{
    [JsonRequired] public int Version { get; set; } = 2;
    [JsonRequired] public bool MigrationComplete { get; set; }
    [JsonRequired] public List<GestureDefinition> Gestures { get; set; } = new();
    [JsonRequired] public List<ProfileMacroReference> Macros { get; set; } = new();
    [JsonRequired] public List<BindingDefinition> Bindings { get; set; } = new();
    [JsonRequired] public List<MigrationSource> Sources { get; set; } = new();
    [JsonRequired] public Dictionary<string, string> MigrationIds { get; set; } = new();
    // DEPRECATED / DEACTIVATED (legacy App Groups — kept only for backward compatibility with existing profiles and tests)
    public List<ApplicationClass> Classes { get; set; } = new();
    // DEPRECATED / DEACTIVATED (legacy App Groups — kept only for backward compatibility with existing profiles and tests)
    public List<MacroTemplate> Templates { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MacroGroup>? MacroGroups { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? MacroGroupAssignments { get; set; }
    internal static bool ValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 128 && !id.Contains('\0');

    internal static void EnsureMacroGroupDefaults(ProfileDocument d)
    {
        if (d.MacroGroups == null)
            d.MacroGroups = MacroGroup.CreateDefaults();
        var builtIn = d.MacroGroups.FirstOrDefault(g => string.Equals(g.Id, MacroGroup.BuiltInControlsId, StringComparison.Ordinal));
        if (builtIn == null)
            d.MacroGroups.Insert(0, new MacroGroup { Id = MacroGroup.BuiltInControlsId, Name = "Built-in Controls", Locked = true });
        else
        {
            builtIn.Name = "Built-in Controls";
            builtIn.Locked = true;
        }
        d.MacroGroupAssignments ??= new(StringComparer.Ordinal);
    }

    internal static string ResolveMacroGroupId(ProfileDocument d, ProfileMacroReference macro, AutomationMacroDefinition? def)
    {
        EnsureMacroGroupDefaults(d);
        if (WindowsMacroService.IsBuiltInProtected(macro.StoreId))
            return MacroGroup.BuiltInControlsId;

        var groupIds = d.MacroGroups!.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        if (d.MacroGroupAssignments != null && d.MacroGroupAssignments.TryGetValue(macro.Id, out var assigned))
        {
            if (string.IsNullOrEmpty(assigned)) return "";
            if (groupIds.Contains(assigned) && assigned != MacroGroup.BuiltInControlsId) return assigned;
        }

        if (def?.Steps != null && def.Steps.Any(s =>
                s.Kind == WindowsStepKind.SystemCommand
                && SystemCommandCall.TryParse(s.Text, out var call, out _)
                && string.Equals(call.Id, "sound.play", StringComparison.OrdinalIgnoreCase)))
        {
            if (groupIds.Contains(MacroGroup.SoundClipsId)) return MacroGroup.SoundClipsId;
        }

        if (macro.Kind is ProfileMacroKind.Windows or ProfileMacroKind.Electron)
        {
            if (groupIds.Contains(MacroGroup.WindowAppMacrosId)) return MacroGroup.WindowAppMacrosId;
        }
        else if (macro.Kind == ProfileMacroKind.System)
        {
            if (groupIds.Contains(MacroGroup.SystemScriptMacrosId)) return MacroGroup.SystemScriptMacrosId;
        }

        return "";
    }

    internal static void EnsureDefaults(ProfileDocument d)
    {
        EnsureMacroGroupDefaults(d);
        // Seeds only on upgrade from v1 or for a new document: a user who deletes every class keeps an empty list.
        if (d.Version >= 2 && d.Classes != null && d.Templates != null) return;
        d.Classes ??= new();
        d.Templates ??= new();
        if (d.Classes.Count == 0)
        {
            string[] names = { "Browsers", "Text Editors", "PDF Readers", "Office", "Code Editors", "Media" };
            foreach (var ad in names)
            {
                d.Classes.Add(new ApplicationClass {
                    Id = ProfileStore.StableId("class:" + ad),
                    Name = ad,
                    Members = new()
                });
            }
        }
        if (d.Templates.Count == 0)
        {
            void Add(string sinifAdi, string taslakAdi, string[] steps)
            {
                d.Templates.Add(new MacroTemplate {
                    Id = ProfileStore.StableId("template:" + sinifAdi + ":" + taslakAdi),
                    Name = taslakAdi,
                    ClassId = ProfileStore.StableId("class:" + sinifAdi),
                    Description = "",
                    SuggestedSteps = new List<string>(steps)
                });
            }

            Add("Browsers", "Open new tab", new[] {
                "Target: pick the browser window with AltGr",
                "Click step on the New Tab button",
                "Verify tab count increased with a Wait step"
            });
            Add("Browsers", "Type in address bar", new[] {
                "Target: pick the address bar with AltGr",
                "Type text step",
                "Enable Bring to front if needed"
            });
            Add("Text Editors", "Insert and verify text", new[] {
                "Target: pick the editor area with AltGr",
                "Append text step",
                "Verify with a Wait for text step"
            });
            Add("PDF Readers", "Search text", new[] {
                "Target: pick the search box with AltGr",
                "Type search query",
                "Wait for results indicator"
            });
            Add("Office", "Save and verify", new[] {
                "Target: pick the Save button with AltGr",
                "Click step",
                "Wait for saved indicator"
            });
            Add("Media", "Play / pause", new[] {
                "Target: pick the play/pause button with AltGr",
                "Click or toggle step",
                "Wait for state change"
            });
        }
        d.Version = 2;
    }
}

internal static class TriggerCompatibility
{
    internal static TriggerRef? SystemTrigger(string text)
    {
        var match = Regex.Match(text, @"^BOLGE_([1-6])_TAP_([1-3])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (match.Success) return TriggerRef.Tap(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value));
        match = Regex.Match(text, @"^BOLGE_([1-6])_(LEFT|RIGHT)_CLICK$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (match.Success) return TriggerRef.Click(int.Parse(match.Groups[1].Value), match.Groups[2].Value.Equals("LEFT", StringComparison.OrdinalIgnoreCase) ? RegionButton.Left : RegionButton.Right);
        return text.ToUpperInvariant() switch {
            "SOL_KENAR_YUKARI" => TriggerRef.Swipe(TouchpadEdge.Left, SwipeDirection.Up),
            "SOL_KENAR_ASAGI" => TriggerRef.Swipe(TouchpadEdge.Left, SwipeDirection.Down),
            "ALT_KENAR_SOLA" => TriggerRef.Swipe(TouchpadEdge.Bottom, SwipeDirection.Left),
            "ALT_KENAR_SAGA" => TriggerRef.Swipe(TouchpadEdge.Bottom, SwipeDirection.Right),
            "UST_KENAR_SOLA" => TriggerRef.Swipe(TouchpadEdge.Top, SwipeDirection.Left),
            "UST_KENAR_SAGA" => TriggerRef.Swipe(TouchpadEdge.Top, SwipeDirection.Right), _ => null
        };
    }
}
