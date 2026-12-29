using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed record BlockSpec(string Category, string Icon, string Title, WindowsStepKind Kind, string Command = "");
internal static class MacroBlockCatalog
{
    internal static readonly string[] Categories = { "Flow", "Timing", "Screen & Vision", "Windows", "Keyboard", "Variables", "Text", "Prompts & Alerts", "Windows Clipboard", "Multi-Clipboard (1–6)", "Files", "Web", "Office", "Audio & Media", "System & Power" };
    internal static readonly BlockSpec[] All = new BlockSpec[] {
        new("Flow", "◇", "If", WindowsStepKind.IfBegin),
        new("Flow", "↻", "Repeat N times", WindowsStepKind.LoopBegin, "group.repeat"),
        new("Flow", "↻", "For each item", WindowsStepKind.LoopBegin, "group.forEach"),
        new("Flow", "⏱", "Time limit group", WindowsStepKind.TimeLimitBegin, "group.timeLimit"),
        new("Timing", "◷", "Wait", WindowsStepKind.Delay),
        new("Timing", "◷", "Wait for new window", WindowsStepKind.WaitForNewWindow),
        new("Timing", "◷", "Wait until element appears", WindowsStepKind.WaitForElement),
        new("Timing", "◷", "Wait until element disappears", WindowsStepKind.WaitForElementGone),
        new("Timing", "◷", "Wait for text", WindowsStepKind.WaitForText),
        new("Screen & Vision", "⌖", "Click point", WindowsStepKind.PointClick),
        new("Screen & Vision", "⌖", "Drag / draw", WindowsStepKind.PointDrag),
        new("Screen & Vision", "⌖", "Find and click image", WindowsStepKind.SystemCommand, "image.click"),
        new("Screen & Vision", "⌖", "Hover mouse over", WindowsStepKind.SystemCommand, "mouse.hover"),
        new("Screen & Vision", "◷", "Wait for image", WindowsStepKind.SystemCommand, "image.wait"),
        new("Screen & Vision", "═", "Set slider", WindowsStepKind.SystemCommand, "slider.set"),
        new("Screen & Vision", "↕", "Scroll page", WindowsStepKind.SystemCommand, "input.scroll"),
        new("Screen & Vision", "☰", "Open custom context menu", WindowsStepKind.SystemCommand, "menu.show"),
        new("Windows", "⊕", "Pick app element", WindowsStepKind.Unsupported),
        new("Windows", "▤", "Right-click element", WindowsStepKind.ContextMenu),
        new("Windows", "▤", "Run context menu action", WindowsStepKind.SystemCommand, "context.action"),
        new("Windows", "↗", "Bring window to front", WindowsStepKind.FocusWindow),
        new("Windows", "⊞", "Switch virtual desktop", WindowsStepKind.SystemCommand, "desktop.switch"),
        new("Keyboard", "⌨", "Send shortcut", WindowsStepKind.SendShortcut),
        new("Keyboard", "⌨", "Type text", WindowsStepKind.TypeText),
        new("Keyboard", "▤", "Read selected text", WindowsStepKind.ReadSelection),
        new("Keyboard", "⌨", "Replace selected text", WindowsStepKind.ReplaceSelection),
        new("Keyboard", "↗", "Send Windows shortcut", WindowsStepKind.SystemCommand, "shell.shortcut"),
        new("Windows Clipboard", "▤", "Clear Windows Clipboard", WindowsStepKind.SystemCommand, "clipboard.clear"),
        new("Multi-Clipboard (1–6)", "▤", "Open Multi-Clipboard panel", WindowsStepKind.SystemCommand, "clipboard.openLayer"),
        new("Multi-Clipboard (1–6)", "▤", "Save text, image, or file to slot", WindowsStepKind.SystemCommand, "clipboard.slotSetText"),
        new("Multi-Clipboard (1–6)", "▤", "Copy selection to slot", WindowsStepKind.SystemCommand, "clipboard.slotCopy"),
        new("Multi-Clipboard (1–6)", "▤", "Paste from slot", WindowsStepKind.SystemCommand, "clipboard.slotPaste"),
        new("Multi-Clipboard (1–6)", "▤", "Save Windows Clipboard to slot", WindowsStepKind.SystemCommand, "clipboard.slotCaptureCurrent"),
        new("Multi-Clipboard (1–6)", "▤", "Load slot into Windows Clipboard", WindowsStepKind.SystemCommand, "clipboard.slotLoad"),
        new("Multi-Clipboard (1–6)", "▤", "Clear slot", WindowsStepKind.SystemCommand, "clipboard.slotClear"),
        new("Multi-Clipboard (1–6)", "▤", "Clear all slots", WindowsStepKind.SystemCommand, "clipboard.clearAll"),
        new("Files", "↗", "Open folder", WindowsStepKind.SystemCommand, "open.folder"),
        new("Office", "▤", "Start PowerPoint slideshow", WindowsStepKind.SystemCommand, "office.ppt.start"),
        new("Office", "▤", "Next slide", WindowsStepKind.SystemCommand, "office.ppt.next"),
        new("Office", "▤", "Previous slide", WindowsStepKind.SystemCommand, "office.ppt.previous"),
        new("Office", "▤", "End PowerPoint slideshow", WindowsStepKind.SystemCommand, "office.ppt.end"),
        new("Office", "▤", "Write to active Excel cell", WindowsStepKind.SystemCommand, "office.excel.writeCell"),
        new("Office", "▤", "Run Excel macro", WindowsStepKind.SystemCommand, "office.excel.runMacro"),
        new("Office", "▤", "Insert text in Word document", WindowsStepKind.SystemCommand, "office.word.insertText"),
        new("Office", "▤", "Save active Office document", WindowsStepKind.SystemCommand, "office.save"),
        new("Audio & Media", "♪", "Set system volume", WindowsStepKind.SystemCommand, "audio.setSystemVolume"),
        new("Audio & Media", "♪", "Toggle system mute", WindowsStepKind.SystemCommand, "audio.toggleSystemMute"),
        new("Audio & Media", "♪", "Set app volume", WindowsStepKind.SystemCommand, "audio.setAppVolume"),
        new("Audio & Media", "♪", "Adjust app volume", WindowsStepKind.SystemCommand, "audio.adjustAppVolume"),
        new("Audio & Media", "♪", "Toggle app mute", WindowsStepKind.SystemCommand, "audio.toggleAppMute"),
        new("Audio & Media", "♪", "Play / pause", WindowsStepKind.SystemCommand, "media.playPause"),
        new("Audio & Media", "♪", "Next track", WindowsStepKind.SystemCommand, "media.next"),
        new("Audio & Media", "♪", "Previous track", WindowsStepKind.SystemCommand, "media.previous"),
        new("Audio & Media", "♪", "Stop media", WindowsStepKind.SystemCommand, "media.stop"),
        new("Audio & Media", "♪", "Play sound clip", WindowsStepKind.SystemCommand, "sound.play"),
        new("Audio & Media", "♪", "Stop sound clip", WindowsStepKind.SystemCommand, "sound.stop"),
        new("Audio & Media", "♪", "Stop all sound clips", WindowsStepKind.SystemCommand, "sound.stopAll"),
        new("System & Power", "↗", "Open Windows Settings page", WindowsStepKind.SystemCommand, "open.settings"),
        new("System & Power", "◉", "Set display brightness", WindowsStepKind.SystemCommand, "display.externalBrightness"),
        new("System & Power", "◉", "Set light / dark theme", WindowsStepKind.SystemCommand, "theme.setMode"),
        new("System & Power", "◉", "Project screen", WindowsStepKind.SystemCommand, "display.project"),
        new("System & Power", "◉", "Turn off display", WindowsStepKind.SystemCommand, "system.monitorOff"),
        new("System & Power", "◉", "Lock PC", WindowsStepKind.SystemCommand, "system.lock"),
        new("System & Power", "◉", "Sleep PC", WindowsStepKind.SystemCommand, "system.sleep"),
        new("System & Power", "◉", "Keep PC awake", WindowsStepKind.SystemCommand, "power.keepAwake"),
        new("System & Power", "◉", "Switch power plan", WindowsStepKind.SystemCommand, "power.setScheme"),
        new("System & Power", "◉", "Wi-Fi / Bluetooth", WindowsStepKind.SystemCommand, "radio.set"),
    }.Concat(MacroLocalCommands.Commands.Select(c => new BlockSpec(c.Category, "◇", c.Title, WindowsStepKind.SystemCommand, c.Id)))
     .OrderBy(s => Array.IndexOf(Categories, s.Category))
     .ThenBy(s => ClipboardOrder(s.Command))
     .ToArray();
    private static int ClipboardOrder(string command) => command switch
    {
        "clipboard.setText" => 0,
        "clipboard.read" => 1,
        "clipboard.save" => 2,
        "clipboard.restore" => 3,
        "clipboard.clear" => 4,
        "clipboard.openLayer" => 0,
        "clipboard.slotSetText" => 1,
        "clipboard.slotCopy" => 2,
        "clipboard.slotPaste" => 3,
        "clipboard.slotCaptureCurrent" => 4,
        "clipboard.slotLoad" => 5,
        "clipboard.slotClear" => 6,
        "clipboard.clearAll" => 7,
        _ => 0
    };
    internal static bool SearchText(string text,string query) => CultureInfo.InvariantCulture.CompareInfo.IndexOf(text,query,CompareOptions.IgnoreCase)>=0;
    internal static IReadOnlyList<BlockSpec> Search(string query) => All.Where(s => CultureInfo.InvariantCulture.CompareInfo.IndexOf(s.Title + " " + s.Category, query, CompareOptions.IgnoreCase) >= 0).ToArray();
    internal static Color ColorFor(WindowsMacroStep step) => MacroFlow.Marker(step.Kind) ? ColorTranslator.FromHtml("#AB65D8") : !step.Palette ? ColorTranslator.FromHtml("#4A4F58")
        : step.Kind == WindowsStepKind.Delay || step.Kind is WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone or WindowsStepKind.WaitForText or WindowsStepKind.WaitForNewWindow
        ? ColorTranslator.FromHtml("#8A6A1F")
        : step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _)
            ? ColorTranslator.FromHtml(call.Id.StartsWith("clipboard.", StringComparison.Ordinal) ? "#1F7F78" : call.Id.StartsWith("sound.", StringComparison.Ordinal) ? "#8C4FA0" : call.Id.StartsWith("wait.", StringComparison.Ordinal) ? "#8A6A1F" : "#2F6FB0")
            : ColorTranslator.FromHtml("#3F7F3F");
    // Döngü ve süre grubu çerçevesi: Akış renginin açık tonu.
    internal static readonly Color GroupLight = ColorTranslator.FromHtml("#D3B1EC");
    internal static bool LoopGroup(WindowsStepKind kind) => kind is WindowsStepKind.LoopBegin or WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitBegin or WindowsStepKind.TimeLimitEnd;
    internal static string Icon(WindowsMacroStep step) => !step.Palette ? "▣" : step.Kind == WindowsStepKind.Delay ? "◷" : step.Kind == WindowsStepKind.SystemCommand ? "◉" : "↗";
    internal static string Text(WindowsMacroStep step)
    {
        string text;
        string name = string.IsNullOrWhiteSpace(step.Element.Name) ? step.Element.ControlType : step.Element.Name;
        if (WindowsVisual.Kind(step.Kind)) text = step.Visual is not { } visual ? "Re-record visual step"
            : (step.Kind == WindowsStepKind.PointDrag ? $"Drag · {visual.Points.Length} points"
                : $"Click point · inside {name} ({visual.Points[0][0]*100:0.##}%, {visual.Points[0][1]*100:0.##}%)")
                + (visual.RelaxedVisual ? " · relaxed" : "");
        else if (step.Kind == WindowsStepKind.IfBegin) text = "If";
        else if (step.Kind == WindowsStepKind.LoopBegin) text = LoopTitle(step);
        else if (step.Kind == WindowsStepKind.TimeLimitBegin) text = "Time limit group";
        else if (step.Kind is WindowsStepKind.LoopEnd) text = "End loop";
        else if (step.Kind is WindowsStepKind.TimeLimitEnd) text = "End time limit";
        else if (step.Kind is WindowsStepKind.Else or WindowsStepKind.EndIf) text = WindowsDraft.ActionLabel(step.Kind);
        else if (step.Kind == WindowsStepKind.ContextMenu) text = "Right-click → pick from menu";
        else if (TargetKeyboard.Kind(step.Kind)) text = WindowsDraft.ActionLabel(step.Kind);
        else if (step.Kind == WindowsStepKind.Delay) text = MacroDelay.FormatTitle(step.Text);
        else if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _)) {
            text = All.FirstOrDefault(s => s.Command == call.Id)?.Title ?? SystemCommandRegistry.Find(call.Id)?.Title ?? "System action";
            if (call.Id == "var.set") text = "Set " + (call.Args.GetValueOrDefault("name", "") is { Length: > 0 } setName ? setName : "variable");
            else if (call.Id == "var.add") text = "Add to " + (call.Args.GetValueOrDefault("name", "") is { Length: > 0 } addName ? addName : "counter");
            if (call.Args.TryGetValue("level", out string? level)) text += $" {level}%";
            else if (!MacroLocalCommands.Handles(step.Text) && call.Args.Count > 0) text += ": " + string.Join(" · ", call.Args.Values.Where(v => v.Length > 0));
        }
        else text = step.Kind switch {
            WindowsStepKind.InvokeElement => "Click " + name,
            WindowsStepKind.AppendText => "Append to " + name,
            WindowsStepKind.SetText => "Set text of " + name,
            WindowsStepKind.ClearText => "Clear " + name,
            _ => name + " · " + WindowsDraft.ActionLabel(step.Kind, step.Element.ControlType)
        };
        return text.Replace('\r', ' ').Replace('\n', ' ') + (step.Skip ? " · skipped" : "");
    }
    internal static string LoopTitle(WindowsMacroStep step) {
        try { var spec = MacroLoopSpec.Parse(step.Text); return spec.kind == "repeat" ? "Repeat N times" : spec.source == "lines" ? "For each line" : "For each file"; } catch (InvalidDataException) { return "Loop"; }
    }
    internal static string LoopParameterText(WindowsMacroStep step) {
        try {
            var spec = MacroLoopSpec.Parse(step.Text);
            return spec.kind == "repeat" ? $"{spec.count} times" : spec.source == "lines" ? "lines of {{" + spec.value + "}}" : spec.folder + " · " + (spec.pattern.Length == 0 ? "*" : spec.pattern);
        } catch (InvalidDataException) { return "enter value"; }
    }
    internal static string ArrangeParameterText(SystemCommandCall call) {
        string Name(string key, string reference) => call.Args.GetValueOrDefault(key, "") is { Length: > 0 } label ? label : reference is "" or "ana" ? "main" : "section";
        string w1 = Name("window1Name", call.Args.GetValueOrDefault("window1", "ana")), w2 = Name("window2Name", call.Args.GetValueOrDefault("window2", ""));
        string mode = call.Args.GetValueOrDefault("mode", "iki pencere");
        string modeLabel = mode switch { "sol yarı" => "left half", "sağ yarı" => "right half", "tam ekran" => "fullscreen", "ortada %70" => "center 70%", _ => mode };
        return mode is "" or "iki pencere" ? $"{w1} left {call.Args.GetValueOrDefault("ratio", "50")}% · {w2} right" : $"{w1} {modeLabel}";
    }
    internal static bool HasParameters(WindowsMacroStep step) => step.Kind is WindowsStepKind.IfBegin or WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin or WindowsStepKind.ReplaceSelection or WindowsStepKind.SendShortcut or WindowsStepKind.TypeText or WindowsStepKind.Delay or WindowsStepKind.AppendText
        or WindowsStepKind.SetText or WindowsStepKind.WaitForText or WindowsStepKind.SetRangeValue or WindowsStepKind.WaitForNewWindow
        || step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _) && SystemCommandRegistry.Find(call.Id)?.Params.Count > 0;
    private static bool TryTime(string text, out int seconds) { try { seconds = MacroTimeLimitSpec.Parse(text).seconds; return true; } catch (InvalidDataException) { seconds = 0; return false; } }
    // "20'den", "5'ten", "100'den"; sayı değilse "değerinden". Türkçe okunuşa göre -den/-dan/-ten/-tan.
    internal static string Ablative(string arg) {
        string s = arg.Trim();
        if (s.Length == 0) return "değerinden";
        if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n > 999) return s + " değerinden";
        string suffix;
        if (n >= 100 && n % 100 == 0) suffix = (n / 100) switch { 3 or 4 => "ten", 6 or 9 => "dan", _ => "den" };
        else if (n % 10 != 0) suffix = (n % 10) switch { 1 or 2 or 7 or 8 => "den", 3 or 4 or 5 => "ten", _ => "dan" };
        else suffix = n == 0 ? "dan" : (n / 10 % 10) switch { 1 or 3 or 9 => "dan", 4 or 6 => "tan", 7 => "ten", _ => "den" };
        return s + "'" + suffix;
    }
    // Yeni (blok-5) komutların kart parametresi; null = genel biçim.
    internal static Func<string, string?> MacroNameLookup { get; set; } = _ => null;
    internal static string WindowLabel(SystemCommandCall call, string key) => call.Args.GetValueOrDefault(key + "Name", "") is { Length: > 0 } label ? label : call.Args.GetValueOrDefault(key, "ana") is "" or "ana" ? "main window" : "section window";
    internal static string? NewCommandParameter(SystemCommandCall call) {
        string A(string key, string fallback = "") => call.Args.GetValueOrDefault(key, "") is { Length: > 0 } v ? v : fallback;
        string MapChoice(string v) => v switch {
            "sessiz" => "mute", "açık" => "unmute", "değiştir" => "toggle",
            "Aşağı" => "Down", "Yukarı" => "Up", "Sola" => "Left", "Sağa" => "Right",
            "küçült" => "minimize", "büyüt" => "maximize", "üstte tut" => "always on top", "üstte tutmayı bırak" => "unpin",
            "Otomatik (aktif uygulama + genel)" => "Auto (active app + global)",
            "Tüm makrolar" => "All macros",
            _ => v
        };
        return call.Id switch {
            "var.set" => A("value", "empty"), "var.add" => A("amount", "1"), "math.eval" => A("expression", "enter value"),
            "macro.run" => A("macroId") is { Length: > 0 } id ? MacroNameLookup(id) ?? "macro not found" : "select macro",
            "audio.micMute" => MapChoice(A("state", "sessiz")), "audio.adjustMicVolume" => A("delta", "5") + "%", "audio.adjustAppVolume" => A("app", "active app") + " " + A("delta", "5") + "%", "audio.setOutputDevice" => A("deviceName", "select device"), "speech.say" => A("text", "enter value"),
            "state.save" or "state.restore" => A("name", MacroStateService.DefaultName),
            "overlay.show" => A("text", "enter value") + " · " + A("seconds", "3") + " s",
            "slider.set" => (A("mode", "Yüzdeye getir").StartsWith("Artır", StringComparison.OrdinalIgnoreCase) ? A("value", "+10") : A("value", "50").TrimStart('%') + "%"),
            "input.scroll" => MapChoice(A("direction", "Aşağı")) + " · " + A("amount", "5") + " steps",
            "menu.show" => MapChoice(A("filter", "Otomatik (aktif uygulama + genel)")),
            "context.action" => A("menuPath") is { Length: > 0 } mp ? mp : A("acceleratorKey") is { Length: > 0 } ak ? ak : A("shellVerb", "enter action"),
            "window.state" => WindowLabel(call, "window") + " · " + MapChoice(A("state", "küçült")), "window.close" => WindowLabel(call, "window"),
            "window.returnPrevious" => "previous window",
            "layout.save" => A("name", "enter name") + " · " + MacroBlock5C.EntryCount(call) + " windows",
            "layout.apply" => A("name", "select name") + (A("launchMissing") == "evet" ? " · launch missing" : ""),
            _ => null
        };
    }
    internal static string ConditionText(WindowsMacroStep step) {
        try { var c = MacroCondition.Parse(step.Text); return c.kind switch { "empty" => "[" + c.value + "] is empty", "notEmpty" => "[" + c.value + "] is not empty", "contains" => "[" + c.value + "] contains " + c.arg, "equals" => "[" + c.value + "] = " + c.arg, "elementVisible" => "element is visible", "foregroundApp" => c.arg + " is in front", "fileExists" => c.arg + " exists", "greater" => "[" + c.value + "] > " + c.arg, "less" => "[" + c.value + "] < " + c.arg, "elementEnabled" => "element is enabled", "imageVisible" => "image visible (" + c.arg + ")", _ => "pick condition" }; } catch { return "pick condition"; }
    }
    internal static string ParameterText(WindowsMacroStep step) => step.Kind == WindowsStepKind.IfBegin ? ConditionText(step)
        : step.Kind == WindowsStepKind.LoopBegin ? LoopParameterText(step)
        : step.Kind == WindowsStepKind.TimeLimitBegin ? (TryTime(step.Text, out int limit) ? limit + " s" : "enter value")
        : step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var arrange, out _) && arrange.Id == "window.arrange" ? ArrangeParameterText(arrange)
        : step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var fresh, out _) && NewCommandParameter(fresh) is { } freshText ? freshText
        : step.Kind == WindowsStepKind.Delay
        ? MacroDelay.ToEditableSecondsText(step.Text) + " s" : step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _)
            ? call.Id == "script.powershell" ? call.Args.GetValueOrDefault("script", "").Split(new[]{'\r','\n'})[0] : call.Id == "power.shutdown" ? call.Args.GetValueOrDefault("delayMin", "0") + " min · " + (call.Args.GetValueOrDefault("action", "kapat") switch { "yeniden başlat" => "restart", "oturumu kapat" => "sign out", _ => "shut down" }) : string.Join(" · ", call.Args.Select(a => a.Key == "level" ? a.Value + "%" : a.Value)).Trim()
            : step.Text.Length == 0 ? "enter value" : step.Text.Replace('\r', ' ').Replace('\n', ' ');
    internal static string? LayoutName(WindowsMacroStep step) => step.Kind == WindowsStepKind.SystemCommand && !step.Skip && SystemCommandCall.TryParse(step.Text, out var call, out _) && call.Id == "layout.save" && call.Args.GetValueOrDefault("name", "") is { Length: > 0 } n ? n : null;
    private static string FreeValueName(WindowsDraft draft, string prefix = "değer") {
        var taken = draft.Steps.Select(s => s.Output).Concat(draft.Steps.Select(MacroBlock5.DefinedName)).Where(n => n != null).ToHashSet();
        for (int i = 1; ; i++) if (!taken.Contains(prefix + i) && MacroBlock5.NameOk(prefix + i)) return prefix + i;
    }
    internal static bool SpecRequiresTarget(BlockSpec spec) => spec.Kind switch
    {
        WindowsStepKind.Delay => false,
        WindowsStepKind.IfBegin or WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin => false,
        WindowsStepKind.SystemCommand => MacroBlock4B.NeedsWindow(spec.Command),
        _ => true
    };
    internal static WindowsMacroStep Create(WindowsDraft draft, BlockSpec spec)
    {
        var selected = draft.Selected;
        var element = selected?.Element ?? new WindowsElementSelector("", "", "Window", draft.Target?.ClassName ?? "", draft.Target?.Title ?? "");
        if (spec.Kind == WindowsStepKind.FocusWindow) {
            var target = draft.Steps.Take(draft.SelectedIndex + 1).LastOrDefault(s => s.Kind == WindowsStepKind.WaitForNewWindow)?.NewWindow ?? draft.Target;
            if (target == null) throw new InvalidOperationException("This step requires a target app; pick an element with AltGr first.");
            element = new WindowsElementSelector("", "", "Window", target.ClassName, target.Title) { ScopeClassName = target.ClassName };
        }
        string text = spec.Kind == WindowsStepKind.Delay ? "4000" : spec.Kind == WindowsStepKind.IfBegin ? System.Text.Json.JsonSerializer.Serialize(new MacroCondition("empty", MacroFlow.AvailableAt(draft.Steps, Math.Max(0, draft.SelectedIndex + 1)).FirstOrDefault(s => !MacroValues.Builtins.Contains(s)) ?? "pano")) : "";
        if (spec.Kind == WindowsStepKind.SystemCommand) {
            var info = SystemCommandRegistry.Find(spec.Command) ?? throw new InvalidOperationException("The provider for this command is not loaded.");
            var args = new Dictionary<string, string>();
            foreach (var p in info.Params) {
                if (p.Required) args[p.Name] = p.Kind == "int" ? p.Max.ToString(CultureInfo.InvariantCulture) : p.Kind == "choice" ? p.Choices?.FirstOrDefault() ?? "" : "";
            }
            switch (spec.Command) {
                case "window.arrange": {
                    string? section = draft.Steps.FirstOrDefault(s => s.WindowSection && !string.IsNullOrEmpty(s.WindowBinding))?.WindowBinding;
                    args["mode"] = section == null ? "sol yarı" : "iki pencere"; args["window1"] = "ana"; args["ratio"] = "50";
                    if (section != null) args["window2"] = section;
                    break;
                }
                case "screenshot.save": args["folder"] = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures); args["target"] = "pencere"; break;
                case "web.search": args["site"] = "Google"; break;
                case "time.format": args["format"] = "yyyy-MM-dd"; args["addDays"] = "0"; break;
                case "timer.start": args["name"] = "çalışma"; args["minutes"] = "25"; break;
                case "timer.cancel": case "timer.remaining": args["name"] = "çalışma"; break;
                case "wait.fileUpdated": args["seconds"] = "10"; break;
                case "var.set": args["name"] = FreeValueName(draft); break;
                case "var.add": args["name"] = draft.Steps.Select(MacroBlock5.DefinedName).FirstOrDefault(n => n != null) ?? FreeValueName(draft, "sayaç"); args["amount"] = "1"; break;
                case "image.click": args["button"] = "Sol"; args["timeoutMs"] = "5000"; args["ifNotFound"] = "hata ver"; args["recovery"] = "Otomatik (büyüt + kaydır)"; break;
                case "slider.set": args["mode"] = "Yüzdeye getir"; args["value"] = "50"; args["restoreCursor"] = "Evet"; args["allowBlindFallback"] = "Hayır"; break;
                case "input.scroll": args["direction"] = "Aşağı"; args["amount"] = "5"; args["delayMs"] = "80"; break;
                case "menu.show": args["filter"] = "Otomatik (aktif uygulama + genel)"; break;
                case "context.action": args["strategy"] = "Otomatik"; break;
                case "image.wait": args["mode"] = "Görünene kadar"; args["timeoutMs"] = "5000"; break;
                case "math.eval": args["expression"] = "1 + 1"; break;
                case "stopwatch": args["name"] = "kronometre"; break;
                case "audio.micMute": args["state"] = "sessiz"; break;
                case "audio.adjustMicVolume": args["delta"] = "5"; break;
                case "audio.adjustAppVolume": args["app"] = "auto_active"; args["delta"] = "5"; break;
                case "speech.say": args["text"] = "Hello"; break;
                case "overlay.show": args["text"] = "Hello"; args["seconds"] = "3"; args["size"] = "büyük"; args["position"] = "orta"; break;
                case "state.save": case "state.restore": args["name"] = MacroStateService.DefaultName; break;
                case "window.state": case "window.close": args["window"] = "ana"; if (spec.Command == "window.state") args["state"] = "küçült"; break;
                case "layout.save": args["name"] = "Çalışma alanı"; break;
                case "layout.apply": args["name"] = draft.Steps.Select(LayoutName).FirstOrDefault(n => n != null) ?? ""; args["launchMissing"] = "hayır"; break;
                case "office.save": args["app"] = "word"; break;
                case "desktop.switch": args["index"] = "1"; break;
                case "clipboard.slotSetText": args["slot"] = "1"; args["contentKind"] = "Metin / Değişken"; args["text"] = ""; break;
                case "clipboard.setText": args["mode"] = "Metin / Değişken"; break;
                case "app.pauseMode": args["action"] = "değiştir"; break;
                case "file.newest": args["sortBy"] = "En yeni"; args["includeSubfolders"] = "hayır"; break;
                case "clipboard.slotCopy": case "clipboard.slotPaste": case "clipboard.slotClear": case "clipboard.slotCaptureCurrent": case "clipboard.slotLoad": args["slot"] = "1"; break;
                case "clipboard.openLayer": args["mode"] = "paste"; break;
                case "flow.while": args["conditionKind"] = "equals"; args["maxRounds"] = "50"; break;
                case "file.info": args["field"] = "var_mi"; break;
                case "screen.pickRegionOcr": args["profile"] = ScreenOcrReader.ProfileGeneral; break;
            }
            text = new SystemCommandCall(spec.Command, args).ToJson();
        }
        if (spec.Kind == WindowsStepKind.LoopBegin) text = spec.Command == "group.repeat" ? MacroBlock4B.RepeatJson(3)
            : MacroBlock4B.ForEachFilesJson(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "*.pdf");
        if (spec.Kind == WindowsStepKind.TimeLimitBegin) text = MacroBlock4B.TimeLimitJson(30);
        string? loopItem = spec.Command == "group.forEach" ? (draft.Steps.Any(s => s.Output == "öğe") ? MacroFlow.NextOutput(draft.Steps, "öğe") : "öğe") : null;
        if (spec.Kind is WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone or WindowsStepKind.WaitForText && !WindowsLocate.HasElement(selected))
            throw new InvalidOperationException("Select the recorded element card to wait for first.");
        if (spec.Kind == WindowsStepKind.ContextMenu && !WindowsLocate.HasElement(selected)) throw new InvalidOperationException("Select a recorded element card first.");
        if (spec.Kind == WindowsStepKind.WaitForNewWindow) throw new InvalidOperationException("Select the new window with AltGr.");
        return new(spec.Kind, element, text) { Output = loopItem ?? (spec.Kind == WindowsStepKind.ReadSelection ? MacroFlow.NextOutput(draft.Steps, "metin") : MacroLocalCommands.OutputPrefix(spec.Command) is { } prefix ? MacroFlow.NextOutput(draft.Steps, prefix) : null), Palette = true, TimeoutMs = 10000, AvailableActions = new() { spec.Kind } };
    }
}

// Parametre penceresinin dış bağımlılıkları: kütüphane makroları (kendisi hariç), pencere/ses ortamı. Testler sahte verir.
internal sealed record BlockFormEnvironment(IReadOnlyList<(string Value, string Label)> Macros, IWorkspace? Workspace = null, IWindowPlacement? Placement = null, Func<IReadOnlyList<string>>? Devices = null);
internal sealed class BlockParameterForm : Form
{
    internal static readonly string[] ConditionKinds = { "empty", "notEmpty", "contains", "equals", "elementVisible", "foregroundApp", "fileExists", "greater", "less", "elementEnabled", "imageVisible" };
    internal static readonly string[] ConditionTitles = { "is empty", "is not empty", "contains", "equals", "element visible", "app in front", "file exists", "greater than", "less than", "element enabled", "image visible" };
    internal static bool ConditionUsesValue(string kind) => kind is "empty" or "notEmpty" or "contains" or "equals" or "greater" or "less";
    private readonly Dictionary<string, Control> _inputs = new();
    private readonly WindowsMacroStep _step;
    private readonly SystemCommandInfo? _command;
    // "ana" (ana pencere) + makronun pencere bölümleri; değer: "ana" ya da bölümün WindowBinding kimliği.
    internal static List<(string Value, string Label)> SectionOptions(WindowsDraft? draft) {
        var list = new List<(string, string)> { ("ana", "Main window" + (draft?.Target is { } main && main.Title.Length > 0 ? " — " + main.Title : "")) };
        if (draft != null) foreach (var s in draft.Steps.Where(s => s.WindowSection && !string.IsNullOrEmpty(s.WindowBinding) && s.NewWindow != null)) list.Add((s.WindowBinding!, s.NewWindow!.Title));
        return list;
    }
    // Kayıtlı makro seçilmediyse ana pencerenin ve bölüm pencerelerinin uygulamaları yerleşim listesinde önceden işaretlenir.
    internal static List<string> PreselectExes(WindowsDraft? draft) {
        var list = new List<string>(); if (draft == null) return list;
        if (draft.Target is { ExecutablePath.Length: > 0 } main) list.Add(main.ExecutablePath);
        foreach (var s in draft.Steps.Where(s => s.WindowSection && s.NewWindow is { ExecutablePath.Length: > 0 })) list.Add(s.NewWindow!.ExecutablePath);
        return list;
    }
    internal static List<(string Value, string Label)> LayoutOptions(WindowsDraft? draft) => (draft?.Steps.Select(MacroBlockCatalog.LayoutName).Where(n => n != null).Distinct().Select(n => (n!, n!)) ?? Enumerable.Empty<(string, string)>()).ToList();
    private static IReadOnlyList<string> RealDevices() { try { return RealAudioControl.Instance.OutputDevices(); } catch (Exception) { return Array.Empty<string>(); } }
    private readonly Label _error = new() { AutoSize = true, ForeColor = UiTheme.DangerColor };
    internal WindowsMacroStep Result { get; private set; }
    internal BlockParameterForm(WindowsMacroStep step, bool repeatOnly = false, WindowsDraft? draft = null, int insertion = -1, BlockFormEnvironment? environment = null)
    {
        environment ??= new BlockFormEnvironment(Array.Empty<(string, string)>());
        _step = Result = step;
        var available = draft == null ? MacroValues.Builtins : MacroFlow.AvailableAt(draft.Steps, insertion < 0 ? draft.SelectedIndex : insertion);
        Text = repeatOnly ? "Repeat count" : "Block value"; Name = "blockParameterForm";
        Font = UiTheme.Body; BackColor = UiTheme.Back; ForeColor = UiTheme.Text;
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(510, 300); MinimumSize = new Size(430, 240); StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, AutoScroll = true };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40)); root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        void Add(string key, string label, Control input) {
            int row = root.RowCount++; root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 7, 8, 8) }, 0, row);
            input.Dock = DockStyle.Top; input.Name = "blockParam_" + key; input.AccessibleName = label; root.Controls.Add(input, 1, row); _inputs[key] = input;
        }
        if (repeatOnly) Add("repeat", "How many times?", new NumericUpDown { Minimum = 1, Maximum = int.MaxValue, Value = Math.Max(1, step.Repeat) });
        else if (step.Kind == WindowsStepKind.SendShortcut) Add("text", "Capture shortcut", new ShortcutCaptureBox(step.Text));
        else if (step.Kind == WindowsStepKind.IfBegin) {
            var c = MacroCondition.Parse(step.Text);
            var kinds = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }; kinds.Items.AddRange(ConditionTitles); kinds.SelectedIndex = Math.Max(0, Array.IndexOf(ConditionKinds, c.kind)); Add("conditionKind", "Condition", kinds);
            var names = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }; names.Items.AddRange(available.ToArray()); if(names.Items.Contains(c.value))names.SelectedItem=c.value; else if(names.Items.Count>0)names.SelectedIndex=0; Add("conditionValue", "Variable", names);
            Add("conditionArg", "Compare / exe / path", new MacroFilePathInput(c.arg, available, "path"));
            void ConditionUi() { string kind = ConditionKinds[kinds.SelectedIndex]; names.Enabled = ConditionUsesValue(kind); _inputs["conditionArg"].Enabled = kind is not ("empty" or "notEmpty" or "elementVisible" or "elementEnabled"); _inputs["conditionArg"].AccessibleName = kind == "fileExists" ? "File path" : kind == "imageVisible" ? "Template ID" : kind is "greater" or "less" ? "Number to compare" : "Compare / exe"; }
            kinds.SelectedIndexChanged += (_,_) => ConditionUi(); ConditionUi();
            Add("conditionCase", "Ignore letter case", new CheckBox { Checked = c.ignoreCase });
        }
        else if (step.Kind == WindowsStepKind.LoopBegin) {
            var spec = MacroLoopSpec.Parse(step.Text);
            var kinds = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }; kinds.Items.AddRange(new[] { "repeat count", "each line of text", "each file in folder" });
            kinds.SelectedIndex = spec.kind == "repeat" ? 0 : spec.source == "lines" ? 1 : 2; Add("loopSource", "Type", kinds);
            Add("loopCount", "How many times? (1–100)", new NumericUpDown { Minimum = 1, Maximum = 100, Value = Math.Clamp(spec.count, 1, 100) });
            var names = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }; names.Items.AddRange(available.Where(n => n is not ("sıra" or "öğe")).ToArray());
            if (names.Items.Contains(spec.value)) names.SelectedItem = spec.value; else if (names.Items.Count > 0) names.SelectedIndex = 0; Add("loopValue", "Source variable", names);
            Add("loopFolder", "Folder", new MacroFilePathInput(spec.folder, available, "folder")); Add("loopPattern", "File pattern (e.g. *.pdf)", new TextBox { Text = spec.pattern.Length == 0 ? "*" : spec.pattern });
            void LoopUi() { _inputs["loopCount"].Enabled = kinds.SelectedIndex == 0; names.Enabled = kinds.SelectedIndex == 1; _inputs["loopFolder"].Enabled = _inputs["loopPattern"].Enabled = kinds.SelectedIndex == 2; }
            kinds.SelectedIndexChanged += (_, _) => LoopUi(); LoopUi();
        }
        else if (step.Kind == WindowsStepKind.TimeLimitBegin) Add("limitSeconds", "Max seconds (1–3600)", new NumericUpDown { Minimum = 1, Maximum = 3600, Value = Math.Clamp(MacroTimeLimitSpec.Parse(step.Text).seconds, 1, 3600) });
        else if (step.Kind == WindowsStepKind.Delay) Add("seconds", "Duration (s)", new NumericUpDown { Minimum = 0, Maximum = MacroDelay.MaxSeconds, DecimalPlaces = 3, Increment = 0.5m, Value = int.TryParse(step.Text, out int ms) ? Math.Clamp(ms / 1000m, 0, MacroDelay.MaxSeconds) : 4 });
        else if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _)) {
            _command = SystemCommandRegistry.Find(call.Id);
            foreach (var p in _command?.Params ?? Array.Empty<SystemCommandParam>()) {
                string value = call.Args.GetValueOrDefault(p.Name, call.Id == "script.powershell" && p.Name == "timeoutSec" ? "30" : "");
                Control input;
                if (call.Id == "script.powershell" && p.Name == "window") input = new MacroWindowInput(value);
                else if (p.Kind == "window") input = new MacroSectionInput(value, SectionOptions(draft));
                else if (p.Kind == "macro") input = new MacroSectionInput(value, environment.Macros);
                else if (p.Kind == "layoutName") input = new MacroSectionInput(value, LayoutOptions(draft));
                else if (p.Kind == "device") input = new MacroDeviceInput(value, environment.Devices ?? RealDevices);
                else if (p.Kind == "layout") input = new MacroLayoutInput(value, environment.Workspace ?? Win32Workspace.Instance, environment.Placement ?? new Win32WindowPlacement(), PreselectExes(draft));
                else if (p.Name == "maxAgeMin") input = new TextBox { Text = value };
                else if (p.Kind == "int") input = new NumericUpDown { Minimum = p.Min, Maximum = p.Max, Value = int.TryParse(value, out int n) ? Math.Clamp(n, p.Min, p.Max) : p.Min };
                else if (p.Kind == "choice") {
                    var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                    foreach (var choice in p.Choices ?? Array.Empty<string>()) combo.Items.Add(choice);
                    if (!p.Required) combo.Items.Insert(0, "");
                    if (combo.Items.Contains(value)) combo.SelectedItem = value; else if (combo.Items.Count > 0) combo.SelectedIndex = 0;
                    input = combo;
                } else if (p.Kind == "script") input = new MacroScriptInput(value, available);
                else if (p.Kind is "path" or "folder" or "exe") input = new MacroFilePathInput(value, available, p.Kind);
                else input = p.Kind == "file" ? new MacroPathInput(value, call.Id == "open.app") : new MacroValueInput(value, available);
                Add(p.Name, p.Title, input);
            }
        } else Add("text", step.Kind == WindowsStepKind.SetRangeValue ? "Numeric value" : "Text", new MacroValueInput(step.Text, available));
        if (_command?.Id == "script.powershell") ClientSize = new Size(700, 480);
        int last = root.RowCount++; root.Controls.Add(_error, 0, last); root.SetColumnSpan(_error, 2);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        var ok = UiTheme.Primary("OK"); var cancel = UiTheme.Secondary("Cancel"); cancel.DialogResult = DialogResult.Cancel;
        ok.Click += (_, _) => {
            try {
                if (repeatOnly) {
                    int repeat = (int)((NumericUpDown)_inputs["repeat"]).Value;
                    StepRepetition.Validate(step.Kind, step.Repeatable, repeat, step.Text); Result = step with { Repeat = repeat };
                } else if (_inputs.TryGetValue("conditionKind", out var conditionKind)) {
                    Result = step with { Text = System.Text.Json.JsonSerializer.Serialize(new MacroCondition(ConditionKinds[((ComboBox)conditionKind).SelectedIndex], _inputs["conditionValue"].Text, _inputs["conditionArg"].Text, ((CheckBox)_inputs["conditionCase"]).Checked)) };
                } else if (_inputs.TryGetValue("loopSource", out var loopSource)) {
                    int pick = ((ComboBox)loopSource).SelectedIndex;
                    string json = pick == 0 ? MacroBlock4B.RepeatJson((int)((NumericUpDown)_inputs["loopCount"]).Value)
                        : pick == 1 ? MacroBlock4B.ForEachLinesJson(_inputs["loopValue"].Text) : MacroBlock4B.ForEachFilesJson(_inputs["loopFolder"].Text, _inputs["loopPattern"].Text.Trim());
                    if (MacroLoopSpec.Parse(json).Error() is { } loopError) throw new InvalidOperationException(loopError);
                    Result = step with { Text = json };
                } else if (_inputs.TryGetValue("limitSeconds", out var limitSeconds)) Result = step with { Text = MacroBlock4B.TimeLimitJson((int)((NumericUpDown)limitSeconds).Value) };
                else if (step.Kind == WindowsStepKind.Delay && _inputs.TryGetValue("seconds", out var seconds)) Result = step with { Text = ((int)(((NumericUpDown)seconds).Value * 1000)).ToString(CultureInfo.InvariantCulture) };
                else if (_command != null) {
                    var args = _inputs.ToDictionary(i => i.Key, i => i.Value is NumericUpDown n ? n.Value.ToString(CultureInfo.InvariantCulture) : i.Value.Text);
                    if (_command.Id is "window.arrange" or "window.state" or "window.close") foreach (string key in new[] { "window1", "window2", "window" })
                        if (_inputs.ContainsKey(key))
                        if (_inputs[key] is MacroSectionInput section && section.Text.Length > 0) args[key + "Name"] = section.Label.Length > 24 ? section.Label[..24] : section.Label;
                    var call = new SystemCommandCall(_command.Id, args);
                    if (SystemCommandRegistry.Validate(call) is { } error) throw new InvalidOperationException(error);
                    Result = step with { Text = call.ToJson() };
                } else if (_inputs.TryGetValue("text", out var text)) {
                    if (step.Kind == WindowsStepKind.SendShortcut && !TargetShortcut.TryParse(text.Text, out _, out var shortcutError)) throw new InvalidOperationException(shortcutError);
                    Result = step with { Text = text.Text };
                }
                DialogResult = DialogResult.OK; Close();
            } catch (Exception ex) { _error.Text = ex.Message; }
        };
        buttons.Controls.AddRange(new Control[] { cancel, ok }); AcceptButton = ok; CancelButton = cancel;
        Controls.Add(root); Controls.Add(buttons); UiTheme.Apply(this);
    }
}
