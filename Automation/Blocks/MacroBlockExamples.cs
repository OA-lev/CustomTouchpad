namespace CustomTouchpad;
internal sealed record MacroBlockExample(string Id, string Title, string Description = "", bool RequiresTarget = false);
internal static class MacroBlockExamples
{
    internal static readonly MacroBlockExample[] All =
    {
        new("shutdown", "Shut down in 10 minutes", "Schedules a PC shutdown in 10 minutes and shows a notification."),
        new("pdf", "Move newest PDF to Class folder", "Moves the newest PDF from Downloads to Documents\\Class."),
        new("edge", "Clear Edge browsing data", "Brings Edge to the front and opens the Clear browsing data dialog.", RequiresTarget: true),
        new("pdfEach", "Move every PDF to Class folder", "Loops over all PDFs in Downloads and moves them to Documents\\Class."),
        new("saveCopy", "Save homework and keep dated copy", "Saves the active homework window and creates a timestamped copy.", RequiresTarget: true),
        new("pomodoro", "25-minute focus timer", "Starts a 25-minute focus timer with sound."),
        new("meeting", "Join meeting mode", "Saves audio state, stops media, and mutes the microphone."),
        new("meetingEnd", "End meeting (restore audio)", "Restores your saved audio levels and microphone state."),
        new("batteryLow", "Warn when battery is low", "Shows and speaks a warning if battery is below 20%.")
    };
    internal static void Insert(WindowsDraft draft, string id, int insertion)
    {
        var spec = All.FirstOrDefault(e => e.Id == id) ?? throw new InvalidOperationException("Example not found.");
        if (spec.RequiresTarget && draft.Target == null)
            throw new InvalidOperationException("Pick an element from the target app first.");
        var target = draft.Steps.Take(Math.Clamp(insertion, 0, draft.Steps.Count)).LastOrDefault(s => s.Kind == WindowsStepKind.WaitForNewWindow)?.NewWindow ?? draft.Target;
        if (id == "edge" && (target == null || !Path.GetFileNameWithoutExtension(target.ExecutablePath).Equals("msedge", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Pick an element from an Edge window first.");
        int required = id switch
        {
            "batteryLow" => 10,
            "saveCopy" => 6,
            "pdfEach" => 5,
            "meeting" => target != null ? 5 : 4,
            "pdf" => 4,
            "edge" => 3,
            _ => 2
        };
        if (draft.Steps.Count > 64 - required)
            throw new InvalidOperationException("A macro can contain at most 64 steps.");
        var element = target != null
            ? new WindowsElementSelector("", "", "Window", target.ClassName, target.Title) { ScopeClassName = target.ClassName }
            : new WindowsElementSelector("", "", "Window", "", "");
        var steps = new List<WindowsMacroStep>();
        WindowsMacroStep Local(string command, string? output, params (string, string)[] args)
            => new(WindowsStepKind.SystemCommand, element, new SystemCommandCall(command, args.ToDictionary(a => a.Item1, a => a.Item2)).ToJson()) { Palette = true, Output = output, AvailableActions = new() { WindowsStepKind.SystemCommand } };
        if (id == "shutdown")
        {
            steps.Add(Local("power.shutdown", null, ("action", "kapat"), ("delayMin", "10")));
            steps.Add(Local("notify.show", null, ("başlık", "PC Shutdown"), ("metin", "Shutting down in 10 min")));
        }
        else if (id == "pdf")
        {
            string classFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Class");
            steps.Add(Local("folder.create", null, ("path", classFolder)));
            string newest = MacroFlow.NextOutput(draft.Steps, "dosya");
            steps.Add(Local("file.newest", newest,
                ("folder", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")),
                ("pattern", "*.pdf"),
                ("sortBy", "En yeni"),
                ("includeSubfolders", "hayır")));
            string moved = MacroFlow.NextOutput(draft.Steps.Concat(steps), "dosya");
            steps.Add(Local("file.move", moved, ("source", "{{" + newest + "}}"), ("targetFolder", classFolder), ("ifExists", "yeni ad ver")));
            steps.Add(Local("notify.show", null, ("başlık", "PDF moved"), ("metin", "{{" + moved + "}}")));
        }
        else if (id == "pdfEach")
        {
            string classFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Class");
            draft.InsertPalette(Local("folder.create", null, ("path", classFolder)), insertion++);
            string item = draft.Steps.Any(s => s.Output == "öğe") ? MacroFlow.NextOutput(draft.Steps, "öğe") : "öğe";
            string moved = MacroFlow.NextOutput(draft.Steps, "dosya");
            var begin = new WindowsMacroStep(WindowsStepKind.LoopBegin, element, MacroBlock4B.ForEachFilesJson(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "*.pdf")) { Palette = true, Output = item, AvailableActions = new() { WindowsStepKind.LoopBegin } };
            draft.InsertLoopGroup(begin, insertion);
            draft.InsertPalette(Local("file.move", moved, ("source", "{{" + item + "}}"), ("targetFolder", classFolder), ("ifExists", "yeni ad ver")), insertion + 1);
            draft.InsertPalette(Local("notify.show", null, ("başlık", "PDFs moved"), ("metin", "All PDFs were moved to the Class folder.")), insertion + 3);
            return;
        }
        else if (id == "saveCopy")
        {
            string classFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Class");
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "homework.docx");
            steps.Add(new(WindowsStepKind.SendShortcut, element, "Ctrl+S") { Palette = true, SupportReason = "Keep the document in front; adjust the file path below", AvailableActions = new() { WindowsStepKind.SendShortcut } });
            steps.Add(Local("wait.fileUpdated", null, ("path", file), ("seconds", "10")));
            string stamp = MacroFlow.NextOutput(draft.Steps, "tarih");
            steps.Add(Local("time.format", stamp, ("format", "yyyy-MM-dd_HHmm"), ("addDays", "0")));
            steps.Add(Local("folder.create", null, ("path", classFolder)));
            string copy = MacroFlow.NextOutput(draft.Steps.Concat(steps), "dosya");
            steps.Add(Local("file.copy", copy, ("source", file), ("targetFolder", classFolder), ("newName", "homework_{{" + stamp + "}}.docx"), ("ifExists", "yeni ad ver")));
            steps.Add(Local("notify.show", null, ("başlık", "Copy saved"), ("metin", "{{" + copy + "}}")));
        }
        else if (id == "meeting")
        {
            // Teams window is the macro target when picked: FocusWindow brings it forward.
            steps.Add(Local("state.save", null, ("name", MacroStateService.DefaultName)));
            // media.stop, not playPause: a toggle would start music when nothing is playing.
            steps.Add(Local("media.stop", null));
            steps.Add(Local("audio.micMute", null, ("state", "sessiz")));
            if (target != null)
                steps.Add(new(WindowsStepKind.FocusWindow, element, "") { Palette = true, AvailableActions = new() { WindowsStepKind.FocusWindow } });
            steps.Add(Local("overlay.show", null, ("text", "Microphone muted"), ("seconds", "3"), ("size", "büyük"), ("position", "orta")));
        }
        else if (id == "meetingEnd")
        {
            steps.Add(Local("state.restore", null, ("name", MacroStateService.DefaultName)));
            steps.Add(Local("notify.show", null, ("başlık", "Meeting ended"), ("metin", "Audio settings restored")));
        }
        else if (id == "batteryLow")
        {
            var noBat = new WindowsMacroStep(WindowsStepKind.IfBegin, element, System.Text.Json.JsonSerializer.Serialize(new MacroCondition("equals", "pil", "yok"))) { Palette = true, AvailableActions = new() { WindowsStepKind.IfBegin } };
            draft.InsertIfGroup(noBat, insertion);
            draft.InsertPalette(Local("notify.show", null, ("başlık", "Battery info"), ("metin", "No battery detected on this PC.")), insertion + 1);
            draft.InsertPalette(Local("flow.stop", null, ("mesaj", "No battery detected.")), insertion + 2);
            var condition = new WindowsMacroStep(WindowsStepKind.IfBegin, element, System.Text.Json.JsonSerializer.Serialize(new MacroCondition("less", "pil", "20"))) { Palette = true, AvailableActions = new() { WindowsStepKind.IfBegin } };
            draft.InsertIfGroup(condition, insertion + 5);
            draft.InsertPalette(Local("speech.say", null, ("text", "Battery at {{pil}} percent")), insertion + 6);
            draft.InsertPalette(Local("notify.show", null, ("başlık", "Low battery"), ("metin", "Battery at {{pil}}%; plug in your charger.")), insertion + 7);
            return;
        }
        else if (id == "pomodoro")
        {
            steps.Add(Local("timer.start", null, ("name", "focus"), ("minutes", "25"), ("message", "25 minutes done; take a break."), ("sound", "evet")));
            steps.Add(Local("notify.show", null, ("başlık", "Focus timer"), ("metin", "25-minute timer started")));
        }
        else
        {
            steps.Add(new(WindowsStepKind.FocusWindow, element, "") { Palette = true, AvailableActions = new() { WindowsStepKind.FocusWindow } });
            steps.Add(new(WindowsStepKind.Delay, element, "400") { Palette = true, AvailableActions = new() { WindowsStepKind.Delay } });
            steps.Add(new(WindowsStepKind.SendShortcut, element, "Ctrl+Shift+Delete") { Palette = true, SupportReason = "Use Ctrl+Click to pick the Clear now button", AvailableActions = new() { WindowsStepKind.SendShortcut } });
        }
        foreach (var step in steps) draft.InsertPalette(step, insertion++);
    }
}
