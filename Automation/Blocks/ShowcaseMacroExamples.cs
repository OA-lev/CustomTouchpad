#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CustomTouchpad;

/// <summary>
/// "Örnek Makrolar" galerisindeki 6 öğretici örneği gerçek backend blokları ve
/// doğrulanmış argüman şemalarıyla WindowsDraft içine yükler.
/// </summary>
internal static class ShowcaseMacroExamples
{
    private sealed record ShowcaseSpec(string Id, string Name, string Notice);

    private static readonly ShowcaseSpec[] Specs =
    {
        new(
            "ticket-watcher",
            "Ticket & Seat Watcher",
            "Example draft loaded. Pick the Refresh button and Departure time regions on your own screen before saving."),
        new(
            "clipboard-cleaner",
            "Clipboard Cleaner",
            "Example draft loaded. No screen target required; you can save and run it right away."),
        new(
            "vat-calculator",
            "Clipboard Tax Calculator",
            "Example draft loaded. No screen target required; you can save and run it right away."),
        new(
            "progress-watcher",
            "Stall-Aware Progress Watcher",
            "Example draft loaded. Pick the screen region where the progress percentage appears before saving."),
        new(
            "tab-collector",
            "Browser Tab Collector",
            "Example draft loaded. Pick an element from your browser window (Ctrl+Click) so this macro targets that browser before saving or running."),
        new(
            "approval-auditor",
            "Approval Threshold Auditor",
            "Example draft loaded. Pick the amount row and action button on your own screen before saving.")
    };

    internal static string Populate(string id, WindowsDraft draft)
    {
        var spec = Specs.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Example macro not found: " + id);

        var steps = id switch
        {
            "ticket-watcher" => BuildTicketWatcher(),
            "clipboard-cleaner" => BuildClipboardCleaner(),
            "vat-calculator" => BuildVatCalculator(),
            "progress-watcher" => BuildProgressWatcher(),
            "tab-collector" => BuildTabCollector(),
            "approval-auditor" => BuildApprovalAuditor(),
            _ => throw new InvalidOperationException("Example macro not found: " + id)
        };

        var flowError = MacroFlow.Error(steps);
        if (flowError != null)
            throw new InvalidOperationException($"Example macro flow is invalid ({id}): {flowError}");

        var autoDef = new AutomationMacroDefinition
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = spec.Name,
            Target = new AutomationTarget(AutomationTechnology.System),
            Steps = steps,
            ExecutionPolicy = id == "tab-collector" ? ExecutionPolicy.ForegroundAllowedExplicitly : ExecutionPolicy.ForegroundForbidden,
            BringToFrontBeforeRun = id == "tab-collector"
        };

        draft.LoadSystem(autoDef);
        return spec.Notice;
    }

    private static AutomationStep Cmd(string id, string? output = null, params (string Key, string Value)[] args)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in args)
            dict[k] = v;
        return new AutomationStep(
            WindowsStepKind.SystemCommand,
            null,
            new SystemCommandCall(id, dict).ToJson())
        {
            Output = output
        };
    }

    private static AutomationStep If(string kind, string value, string arg = "", bool ignoreCase = true)
        => new(
            WindowsStepKind.IfBegin,
            null,
            JsonSerializer.Serialize(new MacroCondition(kind, value, arg, ignoreCase)));

    private static AutomationStep Else()
        => new(WindowsStepKind.Else, null, "");

    private static AutomationStep EndIf()
        => new(WindowsStepKind.EndIf, null, "");

    private static AutomationStep Loop(string json, string? output = null)
        => new(WindowsStepKind.LoopBegin, null, json) { Output = output };

    private static AutomationStep LoopEnd()
        => new(WindowsStepKind.LoopEnd, null, "");

    private static AutomationStep Delay(string ms)
        => new(WindowsStepKind.Delay, null, ms);

    private static AutomationStep Shortcut(string keys)
        => new(WindowsStepKind.SendShortcut, null, keys);

    private static List<AutomationStep> BuildTicketWatcher() => new()
    {
        Cmd("var.set", null, ("name", "running"), ("value", "yes")),
        Cmd("flow.while", null, ("conditionKind", "equals"), ("value", "running"), ("arg", "yes"), ("maxRounds", "200")),
        Cmd("image.click", null, ("templateId", "refresh-button"), ("button", "Sol"), ("timeoutMs", "5000"), ("ifNotFound", "hata ver"), ("recovery", "Sadece pencereyi büyüt")),
        Delay("1500"),
        Cmd("screen.readText", "seat_text",
            ("templateId", "departure-time"),
            ("anchorMode", MacroBlock6B.AnchorModeVisualOffset),
            ("profile", ScreenOcrReader.ProfileNumeric),
            ("offsetX", "180"),
            ("offsetY", "0"),
            ("boxWidth", "72"),
            ("boxHeight", "32"),
            ("fallback", "-1")),
        Cmd("text.parse", "seat_count", ("input", "{{seat_text}}"), ("mode", "Sayı"), ("fallback", "-1")),
        If("greater", "seat_count", "0"),
        Cmd("overlay.show", null, ("text", "Open seat found: {{seat_count}} — your turn"), ("seconds", "10"), ("size", "çok büyük"), ("position", "üst")),
        Cmd("speech.say", null, ("text", "Open seat found. Ready for you."), ("voice", ""), ("rate", "0")),
        Cmd("var.set", null, ("name", "running"), ("value", "no")),
        Cmd("flow.break"),
        EndIf(),
        Delay("4000"),
        Cmd("flow.endWhile")
    };

    private static List<AutomationStep> BuildClipboardCleaner() => new()
    {
        If("empty", "pano"),
        Cmd("flow.stop", null, ("mesaj", "Clipboard has no text to clean.")),
        EndIf(),
        Cmd("text.clean", "clean_text", ("value", "{{pano}}"), ("mode", "hepsi")),
        Cmd("clipboard.setText", null, ("mode", "Metin / Değişken"), ("text", "{{clean_text}}")),
        Cmd("notify.show", null, ("başlık", "Windows Clipboard cleaned"), ("metin", "Extra spaces and broken lines fixed."))
    };

    private static List<AutomationStep> BuildVatCalculator() => new()
    {
        If("empty", "pano"),
        Cmd("notify.show", null, ("başlık", "Clipboard empty"), ("metin", "Copy lines containing amounts first.")),
        Cmd("flow.stop", null, ("mesaj", "Clipboard empty")),
        EndIf(),
        Cmd("clipboard.read", "raw_lines"),
        Cmd("ask.choice", "tax_rate", ("soru", "Tax rate (%) to apply?"), ("seçenekler", "0\n10\n20")),
        Cmd("var.set", null, ("name", "subtotal"), ("value", "0")),
        Cmd("var.set", null, ("name", "item_count"), ("value", "0")),
        Loop(MacroBlock4B.ForEachLinesJson("raw_lines"), "line"),
        Cmd("text.parse", "amount", ("input", "{{line}}"), ("mode", "Sayı"), ("fallback", "0")),
        If("greater", "amount", "0"),
        Cmd("var.add", null, ("name", "subtotal"), ("amount", "{{amount}}")),
        Cmd("var.add", null, ("name", "item_count"), ("amount", "1")),
        EndIf(),
        LoopEnd(),
        Cmd("math.eval", "tax_amount", ("expression", "{{subtotal}} * {{tax_rate}} / 100")),
        Cmd("math.eval", "grand_total", ("expression", "{{subtotal}} + {{tax_amount}}")),
        Cmd("overlay.show", null,
            ("text", "{{item_count}} items | Subtotal: {{subtotal}} | Tax {{tax_rate}}%: {{tax_amount}} | Total: {{grand_total}}"),
            ("seconds", "8"),
            ("size", "büyük"),
            ("position", "orta"))
    };

    private static List<AutomationStep> BuildProgressWatcher() => new()
    {
        Cmd("power.keepAwake", null, ("mode", "ac")),
        Cmd("var.set", null, ("name", "running"), ("value", "yes")),
        Cmd("var.set", null, ("name", "last_percent"), ("value", "-1")),
        Cmd("var.set", null, ("name", "stall_count"), ("value", "0")),
        Cmd("flow.while", null, ("conditionKind", "equals"), ("value", "running"), ("arg", "yes"), ("maxRounds", "120")),
        Cmd("screen.readText", "raw_pct",
            ("templateId", "progress-percent"),
            ("anchorMode", MacroBlock6B.AnchorModeDirect),
            ("profile", ScreenOcrReader.ProfilePercentage),
            ("fallback", "0")),
        Cmd("text.parse", "percent", ("input", "{{raw_pct}}"), ("mode", "Sayı"), ("fallback", "0")),
        If("greater", "percent", "99"),
        Cmd("overlay.show", null, ("text", "Process complete (100%)"), ("seconds", "8"), ("size", "büyük"), ("position", "üst")),
        Cmd("speech.say", null, ("text", "Process complete."), ("voice", ""), ("rate", "0")),
        Cmd("var.set", null, ("name", "running"), ("value", "no")),
        Cmd("flow.break"),
        EndIf(),
        If("equals", "percent", "{{last_percent}}"),
        Cmd("var.add", null, ("name", "stall_count"), ("amount", "1")),
        Else(),
        Cmd("var.set", null, ("name", "stall_count"), ("value", "0")),
        Cmd("var.set", null, ("name", "last_percent"), ("value", "{{percent}}")),
        EndIf(),
        If("greater", "stall_count", "2"),
        Cmd("overlay.show", null, ("text", "Stuck at {{percent}}% for 3 checks"), ("seconds", "10"), ("size", "çok büyük"), ("position", "üst")),
        Cmd("speech.say", null, ("text", "Warning, progress has stalled."), ("voice", ""), ("rate", "0")),
        Cmd("var.set", null, ("name", "running"), ("value", "no")),
        Cmd("flow.break"),
        EndIf(),
        Delay("4000"),
        Cmd("flow.endWhile"),
        Cmd("power.keepAwake", null, ("mode", "kapat"))
    };

    private static List<AutomationStep> BuildTabCollector()
    {
        string outPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "ReadingList",
            "tabs_{{tarih}}.md");

        return new()
        {
            Cmd("var.set", null, ("name", "first_url"), ("value", "")),
            Cmd("var.set", null, ("name", "saved_count"), ("value", "0")),
            Loop(MacroBlock4B.RepeatJson(10)),
            Cmd("web.pageInfo", "başlık"),
            If("equals", "sıra", "1"),
            Cmd("var.set", null, ("name", "first_url"), ("value", "{{adres}}")),
            Else(),
            If("equals", "adres", "{{first_url}}"),
            Cmd("flow.break"),
            EndIf(),
            EndIf(),
            Cmd("file.appendText", null, ("path", outPath), ("text", "- [{{başlık}}]({{adres}})")),
            Cmd("var.add", null, ("name", "saved_count"), ("amount", "1")),
            Shortcut("Ctrl+Tab"),
            Delay("400"),
            LoopEnd(),
            Cmd("notify.show", null, ("başlık", "Tabs saved"), ("metin", "{{saved_count}} tabs added to your reading list."))
        };
    }

    private static List<AutomationStep> BuildApprovalAuditor()
    {
        string csvPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "ApprovalLog",
            "log_{{tarih}}.csv");

        return new()
        {
            Cmd("var.set", null, ("name", "limit"), ("value", "10000")),
            Cmd("image.wait", null, ("templateId", "amount-row"), ("mode", "Görünene kadar"), ("timeoutMs", "10000"), ("recovery", "Kapalı")),
            Cmd("screen.readText", "amount_text",
                ("templateId", "amount-row"),
                ("anchorMode", MacroBlock6B.AnchorModeVisualOffset),
                ("profile", ScreenOcrReader.ProfileNumeric),
                ("offsetX", "180"),
                ("offsetY", "0"),
                ("boxWidth", "96"),
                ("boxHeight", "30"),
                ("fallback", "0")),
            Cmd("text.parse", "amount", ("input", "{{amount_text}}"), ("mode", "Sayı"), ("fallback", "0")),
            If("greater", "amount", "{{limit}}"),
            Cmd("overlay.show", null, ("text", "High amount ({{amount}}) — awaiting approval"), ("seconds", "10"), ("size", "çok büyük"), ("position", "üst")),
            Cmd("speech.say", null, ("text", "High amount detected. Waiting for your approval."), ("voice", ""), ("rate", "0")),
            Else(),
            Cmd("image.click", "clicked", ("templateId", "approve-button"), ("button", "Sol"), ("timeoutMs", "4000"), ("ifNotFound", "atla"), ("recovery", "Sadece pencereyi büyüt")),
            Cmd("file.appendText", null, ("path", csvPath), ("text", "{{tarih}};{{saat}};{{amount}};auto")),
            EndIf()
        };
    }
}
