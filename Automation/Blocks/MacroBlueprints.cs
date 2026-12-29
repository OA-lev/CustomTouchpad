#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CustomTouchpad;

public enum BlueprintExecutionScope
{
    SystemBackground,
    BriefFocusReturn
}

public enum BlueprintParamType
{
    MediaTarget,
    NumberRange,
    Boolean,
    Select
}

public sealed record BlueprintSelectOption(string Value, string Label);

public sealed record BlueprintParameter(
    string Key,
    string Label,
    BlueprintParamType Type,
    string DefaultValue,
    double? Min = null,
    double? Max = null,
    double? Step = null,
    string? Unit = null,
    IReadOnlyList<BlueprintSelectOption>? Options = null);

public sealed record BlueprintTriggerPreset(
    TriggerKind Kind,
    int Region,
    int Count,
    SwipeDirection Direction,
    int Fingers,
    string DisplayLabel,
    RegionButton Button = RegionButton.Left)
{
    public TriggerRef ToTriggerRef() => Kind switch
    {
        TriggerKind.RegionTap => TriggerRef.Tap(Region, Math.Max(1, Count)),
        TriggerKind.RegionClick => TriggerRef.Click(Math.Clamp(Region, 1, 9), Button),
        TriggerKind.RegionHold => TriggerRef.Hold(Region),
        TriggerKind.CornerTap => TriggerRef.Corner(Region),
        TriggerKind.MultiTap => TriggerRef.MultiTap(Math.Clamp(Fingers, 3, 4), Math.Max(1, Count)),
        TriggerKind.MultiSwipe => TriggerRef.MultiSwipe(Math.Clamp(Fingers, 3, 4), Direction),
        TriggerKind.MultiHold => TriggerRef.MultiHold(Math.Clamp(Fingers, 3, 4)),
        TriggerKind.MultiPinch => TriggerRef.MultiPinch(Math.Clamp(Fingers, 2, 4)),
        TriggerKind.MultiSpread => TriggerRef.MultiSpread(Math.Clamp(Fingers, 2, 4)),
        TriggerKind.TipTap => TriggerRef.TipTap(Direction),
        TriggerKind.RegionFlick => TriggerRef.Flick(Math.Clamp(Region, 1, 6), Direction),
        _ => throw new NotSupportedException($"Unsupported blueprint trigger kind: {Kind}")
    };
}

public sealed record MacroBlueprint(
    string Id,
    string PackId,
    string Title,
    string Summary,
    string Icon,
    BlueprintExecutionScope Scope,
    bool StealsFocus,
    bool OptionalInPack,
    IReadOnlyList<string> Tags,
    IReadOnlyList<BlueprintParameter> Parameters,
    BlueprintTriggerPreset RecommendedTrigger);

public sealed record BlueprintPack(
    string Id,
    string Title,
    string Subtitle,
    string Category,
    int Priority,
    IReadOnlyList<string> BlueprintIds);

/// <summary>
/// Odak çalmayan hazır Taslak Makrolar kataloğu (Paket 1 Müzik + Paket 2 Toplantı + Paket 3 Windows Hızlı Araçlar)
/// ve standart WindowsMacroDefinition derleyicisi.
/// </summary>
internal static class BlueprintCatalog
{
    private static readonly BlueprintSelectOption[] MediaTargetOptions =
    {
        new("auto_active", "Auto (Active Media)"),
        new("spotify", "Spotify only"),
        new("ytmusic_pwa", "YouTube Music only"),
        new("browser", "Browser media"),
        new("vlc", "VLC")
    };

    private static readonly BlueprintSelectOption[] CommsTargetOptions =
    {
        new("discord", "Discord"),
        new("teams", "Microsoft Teams"),
        new("browser", "Browser (Meet/Zoom)")
    };

    private static readonly BlueprintSelectOption[] SeekDirectionOptions =
    {
        new("10", "+10 s (Forward)"),
        new("-10", "-10 s (Back)"),
        new("30", "+30 s (Forward)"),
        new("-30", "-30 s (Back)")
    };

    private static readonly BlueprintSelectOption[] DesktopIndexOptions =
        Enumerable.Range(1, 9).Select(i => new BlueprintSelectOption(i.ToString(CultureInfo.InvariantCulture), $"Desktop {i}")).ToArray();

    internal static IReadOnlyList<BlueprintPack> Packs { get; } = new[]
    {
        new BlueprintPack(
            "pack.background_music",
            "Background Music Controls",
            "Play, skip, duck, and check the current track without leaving your active window.",
            "Music",
            1,
            new[]
            {
                "music.play_pause",
                "music.next_track",
                "music.prev_track",
                "music.duck_toggle",
                "music.now_playing",
                "music.seek_step",
                "music.like_spotify"
            }),
        new BlueprintPack(
            "pack.meeting_comms",
            "Meeting & Comms Controls",
            "Mute your mic, pause music, and manage voice app volume with a single gesture.",
            "Meetings",
            2,
            new[]
            {
                "meeting.mic_mute",
                "meeting.prep",
                "meeting.end",
                "meeting.comms_duck"
            }),
        new BlueprintPack(
            "pack.windows_gems",
            "Windows Quick Tools",
            "Bind dictation, audio output picker, cast panel, and window snapping to quick triggers.",
            "System",
            3,
            new[]
            {
                "win.dictation_ptt",
                "win.audio_output",
                "win.cast_panel",
                "win.move_monitor_left",
                "win.move_monitor_right",
                "win.snap_left",
                "win.snap_right",
                "win.desktop_toggle",
                "win.desktop_next",
                "win.desktop_switch",
                "win.touchpad_wake",
                "win.custom_context_menu"
            })
    };

    internal static IReadOnlyList<MacroBlueprint> Blueprints { get; } = new[]
    {
        new MacroBlueprint(
            "music.play_pause",
            "pack.background_music",
            "Play / Pause",
            "Pauses or resumes the active media session without switching windows.",
            "play-pause",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "Music", "Media Session" },
            new[]
            {
                new BlueprintParameter("app", "Music App", BlueprintParamType.MediaTarget, "auto_active", Options: MediaTargetOptions),
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.CornerTap, Region: 4, Count: 0, default(SwipeDirection), Fingers: 0, "Bottom-Right Corner Tap")),

        new MacroBlueprint(
            "music.next_track",
            "pack.background_music",
            "Next Track",
            "Skips to the next song without leaving your current window.",
            "skip-forward",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "Music", "Media Session" },
            new[]
            {
                new BlueprintParameter("app", "Music App", BlueprintParamType.MediaTarget, "auto_active", Options: MediaTargetOptions),
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.MultiSwipe, Region: 0, Count: 1, SwipeDirection.Right, Fingers: 3, "3-Finger Swipe Right")),

        new MacroBlueprint(
            "music.prev_track",
            "pack.background_music",
            "Previous Track",
            "Returns to the previous song or restarts the current track.",
            "skip-back",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "Music", "Media Session" },
            new[]
            {
                new BlueprintParameter("app", "Music App", BlueprintParamType.MediaTarget, "auto_active", Options: MediaTargetOptions),
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.MultiSwipe, Region: 0, Count: 1, SwipeDirection.Left, Fingers: 3, "3-Finger Swipe Left")),

        new MacroBlueprint(
            "music.duck_toggle",
            "pack.background_music",
            "Music Duck Toggle",
            "Lowers only music volume without touching games or calls; press again to restore.",
            "volume-duck",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "App Volume", "Toggle" },
            new[]
            {
                new BlueprintParameter("app", "Music App", BlueprintParamType.MediaTarget, "auto_active", Options: MediaTargetOptions),
                new BlueprintParameter("level", "Duck Level", BlueprintParamType.NumberRange, "15", Min: 0, Max: 50, Step: 5, Unit: "%"),
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.RegionTap, Region: 1, Count: 2, default(SwipeDirection), Fingers: 0, "Top-Left Double Tap")),

        new MacroBlueprint(
            "music.now_playing",
            "pack.background_music",
            "Now Playing (HUD)",
            "Displays the current track and artist in a brief on-screen card.",
            "music-info",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "HUD", "Media Session" },
            new[]
            {
                new BlueprintParameter("app", "Music App", BlueprintParamType.MediaTarget, "auto_active", Options: MediaTargetOptions)
            },
            new BlueprintTriggerPreset(TriggerKind.CornerTap, Region: 3, Count: 0, default(SwipeDirection), Fingers: 0, "Bottom-Left Corner Tap")),

        new MacroBlueprint(
            "music.seek_step",
            "pack.background_music",
            "Seek Forward / Back",
            "Jumps forward or back in a song or podcast (when supported by the player).",
            "fast-forward",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "Podcast", "Media Session" },
            new[]
            {
                new BlueprintParameter("app", "Music App", BlueprintParamType.MediaTarget, "auto_active", Options: MediaTargetOptions),
                new BlueprintParameter("seconds", "Jump Duration", BlueprintParamType.Select, "10", Options: SeekDirectionOptions),
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.MultiSwipe, Region: 0, Count: 1, SwipeDirection.Right, Fingers: 4, "4-Finger Swipe Right")),

        new MacroBlueprint(
            "music.like_spotify",
            "pack.background_music",
            "Like Spotify Track",
            "Likes the current Spotify track (Alt+Shift+B).",
            "heart",
            BlueprintExecutionScope.BriefFocusReturn,
            StealsFocus: true,
            OptionalInPack: true,
            new[] { "Brief Focus (~0.3 s)", "Spotify", "Optional" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.RegionHold, Region: 6, Count: 0, default(SwipeDirection), Fingers: 0, "Region 6 Hold")),

        // Pack 2: Meetings & Comms
        new MacroBlueprint(
            "meeting.mic_mute",
            "pack.meeting_comms",
            "Global Mic Mute + HUD",
            "Toggles the default microphone and displays its status on screen.",
            "mic-off",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "Microphone", "HUD" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.RegionTap, Region: 2, Count: 1, default(SwipeDirection), Fingers: 0, "Top-Center Tap")),

        new MacroBlueprint(
            "meeting.prep",
            "pack.meeting_comms",
            "Quick Meeting Mode",
            "Saves your audio state, stops background music, and mutes your microphone.",
            "video",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "Multi-Step", "Meeting" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.MultiTap, Region: 0, Count: 1, default(SwipeDirection), Fingers: 4, "4-Finger Tap")),

        new MacroBlueprint(
            "meeting.end",
            "pack.meeting_comms",
            "End Meeting (Restore Audio)",
            "Restores the audio and microphone state saved before your meeting.",
            "phone-off",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "Meeting" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.MultiSwipe, Region: 0, Count: 1, SwipeDirection.Down, Fingers: 4, "4-Finger Swipe Down")),

        new MacroBlueprint(
            "meeting.comms_duck",
            "pack.meeting_comms",
            "Voice App Duck Toggle",
            "Temporarily lowers Discord or Teams volume to 20%; press again to restore.",
            "headphones",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "App Volume", "Toggle" },
            new[]
            {
                new BlueprintParameter("app", "Voice App", BlueprintParamType.Select, "discord", Options: CommsTargetOptions),
                new BlueprintParameter("level", "Duck Level", BlueprintParamType.NumberRange, "20", Min: 0, Max: 50, Step: 5, Unit: "%"),
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.RegionTap, Region: 3, Count: 1, default(SwipeDirection), Fingers: 0, "Top-Right Tap")),

        // Pack 3: Windows Quick Tools
        new MacroBlueprint(
            "win.dictation_ptt",
            "pack.windows_gems",
            "Push-to-Talk Dictation (Win+H)",
            "Starts Windows Voice Typing while you hold, and stops when you lift your finger.",
            "mic-ptt",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "Push-to-Talk", "Dictation", "Win+H" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.RegionHold, Region: 6, Count: 0, default(SwipeDirection), Fingers: 0, "Region 6 Hold (PTT)")),

        new MacroBlueprint(
            "win.audio_output",
            "pack.windows_gems",
            "Audio Output Picker (Win+Ctrl+V)",
            "Opens the Windows 11 quick audio output switcher for headphones and speakers.",
            "speaker",
            BlueprintExecutionScope.BriefFocusReturn,
            StealsFocus: true,
            OptionalInPack: false,
            new[] { "Opens Panel", "Audio Output", "Win+Ctrl+V" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.CornerTap, Region: 3, Count: 0, default(SwipeDirection), Fingers: 0, "Bottom-Left Corner Tap")),

        new MacroBlueprint(
            "win.cast_panel",
            "pack.windows_gems",
            "Cast Screen / Device (Win+K)",
            "Opens the wireless display and audio Cast panel.",
            "cast",
            BlueprintExecutionScope.BriefFocusReturn,
            StealsFocus: true,
            OptionalInPack: true,
            new[] { "Opens Panel", "Cast", "Win+K" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.CornerTap, Region: 2, Count: 0, default(SwipeDirection), Fingers: 0, "Top-Right Corner Tap")),

        new MacroBlueprint(
            "win.move_monitor_left",
            "pack.windows_gems",
            "Move to Left Monitor",
            "Moves the active window to the left monitor (Win+Shift+←).",
            "monitor-left",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "Monitor", "Window" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.MultiSwipe, Region: 0, Count: 1, SwipeDirection.Left, Fingers: 4, "4-Finger Swipe Left")),

        new MacroBlueprint(
            "win.move_monitor_right",
            "pack.windows_gems",
            "Move to Right Monitor",
            "Moves the active window to the right monitor (Win+Shift+→).",
            "monitor-right",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: false,
            new[] { "No Focus", "Monitor", "Window" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.MultiSwipe, Region: 0, Count: 1, SwipeDirection.Right, Fingers: 4, "4-Finger Swipe Right")),

        new MacroBlueprint(
            "win.snap_left",
            "pack.windows_gems",
            "Snap Window Left",
            "Snaps the active window to the left half of the screen (Win+←).",
            "snap-left",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: true,
            new[] { "No Focus", "Window", "Optional" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.RegionFlick, Region: 4, Count: 0, SwipeDirection.Left, Fingers: 0, "Region 4 Flick Left")),

        new MacroBlueprint(
            "win.snap_right",
            "pack.windows_gems",
            "Snap Window Right",
            "Snaps the active window to the right half of the screen (Win+→).",
            "snap-right",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: true,
            new[] { "No Focus", "Window", "Optional" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.RegionFlick, Region: 6, Count: 0, SwipeDirection.Right, Fingers: 0, "Region 6 Flick Right")),

        new MacroBlueprint(
            "win.desktop_toggle",
            "pack.windows_gems",
            "Show / Hide Desktop",
            "Minimizes all windows to show the desktop; trigger again to restore (Win+D).",
            "desktop-toggle",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: true,
            new[] { "Desktop", "Win+D", "Optional" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.MultiPinch, Region: 0, Count: 0, default(SwipeDirection), Fingers: 3, "3-Finger Pinch")),

        new MacroBlueprint(
            "win.desktop_next",
            "pack.windows_gems",
            "Next Virtual Desktop",
            "Switches to the next virtual desktop (Ctrl+Win+→).",
            "desktop-next",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: true,
            new[] { "Desktop", "Virtual Desktop", "Optional" },
            new[]
            {
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.MultiSpread, Region: 0, Count: 0, default(SwipeDirection), Fingers: 3, "3-Finger Spread")),

        new MacroBlueprint(
            "win.desktop_switch",
            "pack.windows_gems",
            "Switch to Desktop (1–9)",
            "Jumps directly to the chosen virtual desktop number.",
            "desktop-switch",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: true,
            new[] { "Desktop", "Direct Switch", "Optional" },
            new[]
            {
                new BlueprintParameter("index", "Target Desktop", BlueprintParamType.Select, "1", Options: DesktopIndexOptions),
                new BlueprintParameter("showHud", "Show On-Screen HUD", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.MultiPinch, Region: 0, Count: 0, default(SwipeDirection), Fingers: 2, "2-Finger Pinch")),

        new MacroBlueprint(
            "win.touchpad_wake",
            "pack.windows_gems",
            "Wake Touchpad",
            "Wakes the touchpad and shows a quick confirmation badge without triggering any app action.",
            "power",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: true,
            new[] { "Wake", "Safe Test", "Alert" },
            new[]
            {
                new BlueprintParameter("showHud", "Show Confirmation", BlueprintParamType.Boolean, "true")
            },
            new BlueprintTriggerPreset(TriggerKind.CornerTap, Region: 2, Count: 0, default(SwipeDirection), Fingers: 0, "Top-Right Corner Tap")),

        new MacroBlueprint(
            "win.custom_context_menu",
            "pack.windows_gems",
            "Custom Context Menu",
            "Opens a quick macro menu beside your cursor filtered for the active app without stealing focus.",
            "menu",
            BlueprintExecutionScope.SystemBackground,
            StealsFocus: false,
            OptionalInPack: true,
            new[] { "Context Menu", "Quick Access", "No Focus" },
            new[]
            {
                new BlueprintParameter("filter", "Menu filter", BlueprintParamType.Select, "Otomatik (aktif uygulama + genel)")
            },
            new BlueprintTriggerPreset(TriggerKind.RegionClick, Region: 6, Count: 0, default(SwipeDirection), Fingers: 0, "Bottom-Right Physical Click", RegionButton.Left))
    };

    internal static MacroBlueprint? FindBlueprint(string id)
        => Blueprints.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));

    internal static BlueprintPack? FindPack(string id)
        => Packs.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    internal static string CompiledMacroId(string blueprintId)
        => "bp-" + blueprintId.Trim().ToLowerInvariant().Replace('.', '-');

    internal static WindowsMacroDefinition Compile(
        MacroBlueprint blueprint,
        IReadOnlyDictionary<string, string>? paramOverrides = null,
        string? customMacroId = null)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in blueprint.Parameters)
            values[p.Key] = p.DefaultValue;
        if (paramOverrides != null)
        {
            foreach (var kv in paramOverrides)
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                    values[kv.Key] = kv.Value.Trim();
        }

        bool showHud = !values.TryGetValue("showHud", out var hudVal)
            || !string.Equals(hudVal, "false", StringComparison.OrdinalIgnoreCase);
        string app = values.TryGetValue("app", out var aVal) ? aVal : "auto_active";
        string appArg = KnownMediaAppMatcher.IsAutoTarget(app) ? "" : app;

        var emptySelector = new WindowsElementSelector("", "", "Window", "", "");
        WindowsMacroStep Sys(string commandId, string? output = null, params (string Key, string Value)[] args)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in args)
                if (!string.IsNullOrEmpty(v)) dict[k] = v;
            return new WindowsMacroStep(WindowsStepKind.SystemCommand, emptySelector, new SystemCommandCall(commandId, dict).ToJson())
            {
                Palette = true,
                Output = output,
                AvailableActions = new() { WindowsStepKind.SystemCommand }
            };
        }

        WindowsMacroStep Hud(string text, int seconds = 2)
            => Sys("overlay.show", null, ("text", text), ("seconds", seconds.ToString(CultureInfo.InvariantCulture)), ("size", MacroBlock5B.DefaultOverlaySize), ("position", "alt"));

        var steps = new List<WindowsMacroStep>();
        void AddShortcut(string key, string hudText, int seconds = 2)
        {
            steps.Add(Sys("shell.shortcut", null, ("key", key)));
            if (showHud) steps.Add(Hud(hudText, seconds));
        }

        switch (blueprint.Id)
        {
            case "music.play_pause":
                steps.Add(Sys("media.playPause", null, ("app", appArg)));
                if (showHud) steps.Add(Hud("⏯ Play / Pause", 1));
                break;

            case "music.next_track":
                steps.Add(Sys("media.next", null, ("app", appArg)));
                if (showHud) steps.Add(Hud("⏭ Next track", 1));
                break;

            case "music.prev_track":
                steps.Add(Sys("media.previous", null, ("app", appArg)));
                if (showHud) steps.Add(Hud("⏮ Previous track", 1));
                break;

            case "music.duck_toggle":
            {
                string level = values.TryGetValue("level", out var lv) ? lv : "15";
                steps.Add(Sys("audio.duckApp", "sonuc", ("app", app), ("level", level)));
                if (showHud) steps.Add(Hud("🔉 {{sonuc}}", 2));
                break;
            }

            case "music.now_playing":
                steps.Add(Sys("media.nowPlaying", "parca", ("app", appArg)));
                steps.Add(Hud("🎵 {{parca}}", 3));
                break;

            case "music.seek_step":
            {
                string sec = values.TryGetValue("seconds", out var sv) ? sv : "10";
                steps.Add(Sys("media.seek", "sonuc", ("seconds", sec), ("app", appArg)));
                if (showHud) steps.Add(Hud("⏩ {{sonuc}}", 1));
                break;
            }

            case "music.like_spotify":
                steps.Add(Sys("media.likeSpotify"));
                if (showHud) steps.Add(Hud("♥ Liked on Spotify", 2));
                break;

            case "meeting.mic_mute":
                steps.Add(Sys("audio.micMute", "mikrofon", ("state", "değiştir")));
                if (showHud) steps.Add(Hud("🎙 {{mikrofon}}", 2));
                break;

            case "meeting.prep":
                steps.Add(Sys("state.save", null, ("name", MacroStateService.DefaultName)));
                steps.Add(Sys("media.stop"));
                steps.Add(Sys("audio.micMute", null, ("state", "sessiz")));
                if (showHud) steps.Add(Hud("🔇 Meeting mode active (Mic muted)", 2));
                break;

            case "meeting.end":
                steps.Add(Sys("state.restore", null, ("name", MacroStateService.DefaultName)));
                if (showHud) steps.Add(Hud("🔊 Meeting ended (Audio restored)", 2));
                break;

            case "meeting.comms_duck":
            {
                string level = values.TryGetValue("level", out var lv) ? lv : "20";
                steps.Add(Sys("audio.duckApp", "sonuc", ("app", app), ("level", level)));
                if (showHud) steps.Add(Hud("🎧 {{sonuc}}", 2));
                break;
            }

            case "win.dictation_ptt":
                AddShortcut("dikte", "🎙 Voice typing active", 2);
                break;

            case "win.audio_output":
                AddShortcut("sescikisi", "🔊 Audio output picker opened", 2);
                break;

            case "win.cast_panel":
                AddShortcut("yayinla", "📺 Cast panel opened", 2);
                break;

            case "win.move_monitor_left":
                AddShortcut("monitoreatsol", "◧ Moved to left monitor", 1);
                break;

            case "win.move_monitor_right":
                AddShortcut("monitoreatsag", "◨ Moved to right monitor", 1);
                break;

            case "win.snap_left":
                AddShortcut("yaslasol", "◧ Snapped left", 1);
                break;

            case "win.snap_right":
                AddShortcut("yaslasag", "◨ Snapped right", 1);
                break;

            case "win.desktop_toggle":
                AddShortcut("masaustu", "🖥 Toggle desktop", 1);
                break;

            case "win.desktop_next":
                AddShortcut("sonrakimasaustu", "➡ Next desktop", 1);
                break;

            case "win.desktop_switch":
            {
                string idx = values.TryGetValue("index", out var iv) && !string.IsNullOrWhiteSpace(iv) ? iv : "1";
                steps.Add(Sys("desktop.switch", null, ("index", idx)));
                if (showHud) steps.Add(Hud($"🖥 Desktop {idx}", 1));
                break;
            }

            case "win.touchpad_wake":
                steps.Add(Sys("overlay.show", null, ("text", "Touchpad ready"), ("seconds", "2"), ("size", "küçük"), ("position", "sağ alt")));
                break;

            case "win.custom_context_menu":
            {
                string filter = values.TryGetValue("filter", out var fv) && !string.IsNullOrWhiteSpace(fv)
                    ? fv : "Otomatik (aktif uygulama + genel)";
                steps.Add(Sys("menu.show", null, ("filter", filter)));
                break;
            }

            default:
                throw new InvalidOperationException($"Unknown blueprint macro: {blueprint.Id}");
        }

        return new WindowsMacroDefinition
        {
            Id = string.IsNullOrWhiteSpace(customMacroId) ? CompiledMacroId(blueprint.Id) : customMacroId,
            Name = blueprint.Title,
            ExecutionPolicy = blueprint.StealsFocus ? ExecutionPolicy.ForegroundAllowedExplicitly : ExecutionPolicy.ForegroundForbidden,
            BringToFrontBeforeRun = false,
            Target = null!,
            Steps = steps
        };
    }

    internal static AutomationMacroDefinition CompileAutomation(
        MacroBlueprint blueprint,
        IReadOnlyDictionary<string, string>? paramOverrides = null,
        string? customMacroId = null)
    {
        var winDef = Compile(blueprint, paramOverrides, customMacroId);
        var autoSteps = winDef.Steps.Select(s => AutomationMapping.Step(s) with
        {
            Element = null,
            TimeoutMs = Math.Clamp(s.TimeoutMs, 100, 30000),
            Palette = true,
            Repeat = Math.Max(1, s.Repeat),
            Skip = false,
            AvailableActions = new[] { s.Kind }
        }).ToList();

        return new AutomationMacroDefinition
        {
            Id = winDef.Id,
            Name = winDef.Name,
            ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
            BringToFrontBeforeRun = false,
            WindowScope = WindowsWindowScope.OnlyListed,
            Target = new AutomationTarget(AutomationTechnology.System),
            Steps = autoSteps
        };
    }

    internal static bool TryExtractParameters(
        MacroBlueprint bp,
        AutomationMacroDefinition existing,
        out Dictionary<string, string> extracted,
        out bool hasManualEdits)
    {
        extracted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        hasManualEdits = false;
        if (existing?.Steps == null)
        {
            foreach (var p in bp.Parameters)
                extracted[p.Key] = p.DefaultValue;
            hasManualEdits = true;
            return false;
        }

        var parsedSteps = new List<SystemCommandCall>();
        bool allCommandsParsed = true;
        foreach (var step in existing.Steps)
        {
            if (step != null && step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _))
                parsedSteps.Add(call);
            else
                allCommandsParsed = false;
        }

        var paramKeys = bp.Parameters.Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (paramKeys.Contains("showHud"))
        {
            bool hasOverlay = parsedSteps.Any(c => string.Equals(c.Id, "overlay.show", StringComparison.OrdinalIgnoreCase));
            extracted["showHud"] = hasOverlay ? "true" : "false";
        }

        foreach (var call in parsedSteps)
        {
            if (paramKeys.Contains("app") && call.Id is "audio.duckApp" or "media.playPause" or "media.next" or "media.previous" or "media.nowPlaying" or "media.seek")
            {
                string appVal = call.Args.GetValueOrDefault("app", "");
                extracted["app"] = string.IsNullOrWhiteSpace(appVal) ? "auto_active" : appVal;
            }
            if (paramKeys.Contains("level") && string.Equals(call.Id, "audio.duckApp", StringComparison.OrdinalIgnoreCase)
                && call.Args.TryGetValue("level", out var levelVal) && levelVal != null)
            {
                extracted["level"] = levelVal;
            }
            if (paramKeys.Contains("seconds") && string.Equals(call.Id, "media.seek", StringComparison.OrdinalIgnoreCase)
                && call.Args.TryGetValue("seconds", out var secVal) && secVal != null)
            {
                extracted["seconds"] = secVal;
            }
            if (paramKeys.Contains("index") && string.Equals(call.Id, "desktop.switch", StringComparison.OrdinalIgnoreCase)
                && call.Args.TryGetValue("index", out var idxVal) && idxVal != null)
            {
                extracted["index"] = idxVal;
            }
            if (paramKeys.Contains("filter") && string.Equals(call.Id, "menu.show", StringComparison.OrdinalIgnoreCase)
                && call.Args.TryGetValue("filter", out var filterVal) && filterVal != null)
            {
                extracted["filter"] = filterVal;
            }
        }

        foreach (var p in bp.Parameters)
        {
            if (!extracted.ContainsKey(p.Key))
                extracted[p.Key] = p.DefaultValue;
        }

        if (!allCommandsParsed)
        {
            hasManualEdits = true;
            return true;
        }

        var expected = CompileAutomation(bp, extracted, existing.Id);
        hasManualEdits = !StepsEquivalent(existing.Steps, expected.Steps);
        return true;
    }

    private static bool StepsEquivalent(IReadOnlyList<AutomationStep> actual, IReadOnlyList<AutomationStep> expected)
    {
        if (actual.Count != expected.Count) return false;
        for (int i = 0; i < actual.Count; i++)
        {
            var a = actual[i];
            var e = expected[i];
            if (a == null || e == null) return false;
            if (a.Kind != e.Kind || a.Skip != e.Skip || !string.Equals(a.Output ?? "", e.Output ?? "", StringComparison.Ordinal))
                return false;
            if (Math.Max(1, a.Repeat) != Math.Max(1, e.Repeat))
                return false;
            if (!SystemCommandCall.TryParse(a.Text, out var ac, out _) || !SystemCommandCall.TryParse(e.Text, out var ec, out _))
                return false;
            if (!string.Equals(ac.Id, ec.Id, StringComparison.OrdinalIgnoreCase))
                return false;
            if (ac.Args.Count != ec.Args.Count)
                return false;
            bool isOverlay = string.Equals(ac.Id, "overlay.show", StringComparison.OrdinalIgnoreCase);
            foreach (var kv in ec.Args)
            {
                if (!ac.Args.TryGetValue(kv.Key, out var actualVal))
                    return false;
                string normActual = isOverlay && string.Equals(kv.Key, "size", StringComparison.OrdinalIgnoreCase)
                    ? MacroBlock5B.NormalizeOverlaySize(actualVal)
                    : actualVal;
                string normExpected = isOverlay && string.Equals(kv.Key, "size", StringComparison.OrdinalIgnoreCase)
                    ? MacroBlock5B.NormalizeOverlaySize(kv.Value)
                    : kv.Value;
                if (!string.Equals(normActual, normExpected, StringComparison.Ordinal))
                    return false;
            }
        }
        return true;
    }

    private static readonly TriggerRef[] AlternativeTriggerPool =
    {
        TriggerRef.Corner(4),
        TriggerRef.Corner(3),
        TriggerRef.Corner(2),
        TriggerRef.Corner(1),
        TriggerRef.Tap(1, 2),
        TriggerRef.Tap(2, 1),
        TriggerRef.Tap(3, 1),
        TriggerRef.Tap(4, 1),
        TriggerRef.Tap(5, 1),
        TriggerRef.Tap(6, 1),
        TriggerRef.MultiSwipe(3, SwipeDirection.Right),
        TriggerRef.MultiSwipe(3, SwipeDirection.Left),
        TriggerRef.MultiSwipe(4, SwipeDirection.Right),
        TriggerRef.MultiSwipe(4, SwipeDirection.Left),
        TriggerRef.MultiSwipe(4, SwipeDirection.Down),
        TriggerRef.MultiTap(3, 1),
        TriggerRef.MultiTap(4, 1),
        TriggerRef.Hold(6),
        TriggerRef.Hold(1),
        TriggerRef.Hold(3)
    };

    internal static TriggerRef? FindAlternativeFreeTrigger(TriggerRef preferred, IReadOnlyList<BindingDefinition> existingBindings)
    {
        var used = new HashSet<TriggerRef>(
            existingBindings.Where(b => b.Enabled && b.ContextCondition.Kind == ContextKind.Global).Select(b => b.TriggerRef));
        if (!used.Contains(preferred)) return preferred;
        foreach (var candidate in AlternativeTriggerPool)
            if (!used.Contains(candidate)) return candidate;
        return null;
    }
}
