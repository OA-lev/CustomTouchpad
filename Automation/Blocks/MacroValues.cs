using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace CustomTouchpad;

internal sealed class MacroValues
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly Func<string?> _clipboard;
    internal MacroValues(Func<string?> clipboard) => _clipboard = clipboard;
    internal static readonly string[] Builtins = { "tarih", "saat", "pano", "gün", "pil", "şarjda", "ağ", "öndeki" };
    // System info values are read lazily; tests inject a fake provider.
    internal ISystemInfo SystemInfo { get; set; } = RealSystemInfo.Instance;
    internal IReadOnlyDictionary<string, string> UserValues() => new Dictionary<string, string>(_values, StringComparer.Ordinal);
    // Tests replace the clock; real runs use the local time.
    internal Func<DateTime> Clock { get; set; } = () => DateTime.Now;
    internal MacroClipboardStash Stash { get; } = new();
    private static readonly Regex Slots = new(@"\{\{\{\{|\{\{([^{}]+)\}\}", RegexOptions.Compiled);
    internal static IEnumerable<string> References(string text) => Slots.Matches(text).Where(m => m.Groups[1].Success).Select(m => m.Groups[1].Value);
    internal static bool ValidName(string name) => Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{Nd}_]{0,63}$") && !Builtins.Contains(name);
    internal void Set(string name, string value) {
        if (!ValidName(name)) throw new InvalidDataException("Değer adı geçersiz: " + name);
        _values[name] = value;
        MacroTrace.Protect(value);
        MacroTrace.Info("step", "value.created", "Değer oluşturuldu.", new { name, length = value.Length });
    }
    internal IReadOnlyDictionary<string,string> Snapshot() {
        var result = new Dictionary<string,string>(_values, StringComparer.Ordinal);
        foreach (var name in Builtins) {
            if (MacroBlock5.SystemValues.Contains(name)) continue;
            if (name == "pano") { try { result[name] = _clipboard() ?? ""; } catch { result[name] = ""; } }
            else result[name] = Get(name);
        }
        return result;
    }
    internal bool TryGetValue(string name, out string value) => _values.TryGetValue(name, out value!);
    internal void Unset(string name) => _values.Remove(name);
    internal string? ClipboardOrNull() => _clipboard();
    internal string Get(string name) => name switch {
        "tarih" => Clock().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        "saat" => Clock().ToString("HH:mm", CultureInfo.InvariantCulture),
        "gün" => Clock().ToString("dddd", CultureInfo.GetCultureInfo("tr-TR")),
        "pano" => _clipboard() ?? throw new InvalidDataException("Panoda metin yok"),
        "pil" => SystemInfo.Battery(), "şarjda" => SystemInfo.Charging(), "ağ" => SystemInfo.Network(), "öndeki" => SystemInfo.Foreground(),
        _ => _values.TryGetValue(name, out var v) ? v : throw new InvalidDataException($"'{name}' değeri bu noktada yok")
    };
    internal static string RenameReferences(string text, string oldName, string newName) => Slots.Replace(text, m => m.Groups[1].Success && m.Groups[1].Value == oldName ? "{{" + newName + "}}" : m.Value);
    internal string Render(string text) => Slots.Replace(text, m => m.Groups[1].Success ? Get(m.Groups[1].Value) : "{{");
    internal AutomationStep Render(AutomationStep step) {
        if (step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _))
            return step with { Text = new SystemCommandCall(call.Id, call.Args.ToDictionary(p => p.Key, p => call.Id == "script.powershell" && p.Key == "script" ? p.Value : Render(p.Value))).ToJson() };
        return step with { Text = Render(step.Text) };
    }
    internal static IEnumerable<string> Texts(AutomationStep step) => step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _)
        ? call.Args.Values : new[] { step.Text };
}

internal sealed record MacroCondition(string kind, string value = "", string arg = "", bool ignoreCase = true)
{
    // Non-numeric returns null (unknown) so conditions abort the run instead of treating it as false.
    private static int? Compare(string a, string b) => MacroBlock5.TryNumber(a, out double x) && MacroBlock5.TryNumber(b, out double y) ? x.CompareTo(y) : null;
    internal static MacroCondition Parse(string text) => JsonSerializer.Deserialize<MacroCondition>(text) ?? throw new InvalidDataException("Koşul eksik.");
    internal bool? Evaluate(MacroValues values) {
        if (kind is "elementVisible" or "elementEnabled" or "foregroundApp" or "imageVisible") return null;
        if (kind == "fileExists") return File.Exists(values.Render(arg)) || Directory.Exists(values.Render(arg));
        string text = kind is "empty" or "notEmpty" && value == "pano" ? values.ClipboardOrNull() ?? "" : values.Get(value), other = values.Render(arg);
        var compare = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
        var options = ignoreCase ? CompareOptions.IgnoreCase : CompareOptions.None;
        return kind switch {
            "greater" => Compare(text, other) is { } g ? g > 0 : null, "less" => Compare(text, other) is { } l ? l < 0 : null,
            "empty" => string.IsNullOrEmpty(text), "notEmpty" => !string.IsNullOrEmpty(text),
            "contains" => compare.IndexOf(text, other, options) >= 0,
            "equals" => compare.Compare(text, other, options) == 0,
            _ => throw new InvalidDataException("Koşul türü desteklenmiyor.")
        };
    }
}

internal interface IAutomationConditionObservation
{
    Task<bool?> ElementVisible(AutomationTarget target, AutomationStep step, CancellationToken token);
    Task<bool?> ElementEnabled(AutomationTarget target, AutomationStep step, CancellationToken token);
}

internal static class MacroFlow
{
    internal static bool Marker(WindowsStepKind kind) => kind is WindowsStepKind.IfBegin or WindowsStepKind.Else or WindowsStepKind.EndIf
        or WindowsStepKind.LoopBegin or WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitBegin or WindowsStepKind.TimeLimitEnd;
    internal static string ItemName(string? output) => string.IsNullOrEmpty(output) ? "öğe" : output;
    internal static string? Error(IEnumerable<AutomationStep> source, IEnumerable<string>? inheritedValues = null) {
        var steps = source as IReadOnlyList<AutomationStep> ?? source.ToList();
        var available = new HashSet<string>(MacroValues.Builtins, StringComparer.Ordinal);
        if (inheritedValues != null) foreach (var name in inheritedValues) if (!string.IsNullOrEmpty(name)) available.Add(name);
        var all = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<(WindowsStepKind Kind, HashSet<string> Parent, bool Else, bool IsWhile)>();
        try {
            foreach (var step in steps) {
                bool isWhileBegin = MacroBlock6C.IsWhileBegin(step);
                bool isWhileEnd = MacroBlock6C.IsWhileEnd(step);
                bool isBreak = MacroBlock6C.IsBreak(step);
                bool isContinue = MacroBlock6C.IsContinue(step);
                if (step.Kind == WindowsStepKind.Else) {
                    if (stack.Count == 0 || stack.Peek().Kind != WindowsStepKind.IfBegin || stack.Peek().Else) return "Değilse için tek bir Eğer gerekir.";
                    var frame = stack.Pop(); available = new(frame.Parent, StringComparer.Ordinal); stack.Push((frame.Kind, frame.Parent, true, false)); continue;
                }
                if (step.Kind is WindowsStepKind.EndIf or WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitEnd || isWhileEnd) {
                    var begin = isWhileEnd ? WindowsStepKind.LoopBegin : step.Kind == WindowsStepKind.EndIf ? WindowsStepKind.IfBegin : step.Kind == WindowsStepKind.LoopEnd ? WindowsStepKind.LoopBegin : WindowsStepKind.TimeLimitBegin;
                    if (stack.Count == 0) return step.Kind == WindowsStepKind.EndIf ? "Eğer grubu dengesiz." : "Grup dengesiz.";
                    if (stack.Peek().Kind != begin || (step.Kind == WindowsStepKind.LoopEnd && stack.Peek().IsWhile) || (isWhileEnd && !stack.Peek().IsWhile))
                        return "Gruplar iç içe kapanmalı; çaprazlama olamaz.";
                    available = stack.Pop().Parent; continue;
                }
                if ((isBreak || isContinue) && !step.Skip) {
                    if (!stack.Any(f => f.Kind == WindowsStepKind.LoopBegin)) return "Döngü dışında kullanılamaz.";
                }
                if (!step.Skip) {
                    var refs = MacroValues.Texts(step).SelectMany(MacroValues.References).ToList();
                    if (step.Kind == WindowsStepKind.IfBegin) {
                        var c = MacroCondition.Parse(step.Text);
                        if (!new[] { "empty", "notEmpty", "contains", "equals", "elementVisible", "foregroundApp", "fileExists", "greater", "less", "elementEnabled", "imageVisible" }.Contains(c.kind)) return "Koşul türü desteklenmiyor.";
                        if (c.kind is not ("elementVisible" or "elementEnabled" or "foregroundApp" or "fileExists" or "imageVisible")) refs.Add(c.value);
                    }
                    if (isWhileBegin && SystemCommandCall.TryParse(step.Text, out var whileCall, out _)) {
                        var wc = MacroBlock6C.ParseWhileCondition(whileCall);
                        if (!MacroBlock6C.WhileConditionKinds.Contains(wc.kind)) return "Koşul türü desteklenmiyor.";
                        if (MacroBlock6C.ConditionUsesValue(wc.kind)) {
                            if (string.IsNullOrWhiteSpace(wc.value)) return "Döngü koşulu için değişken adı gerekli.";
                            refs.Add(wc.value);
                        }
                    }
                    if (step.Kind == WindowsStepKind.LoopBegin) {
                        var spec = MacroLoopSpec.Parse(step.Text);
                        if (spec.Error() is { } loopError) return loopError;
                        if (spec.kind == "forEach" && spec.source == "lines") refs.Add(spec.value);
                    }
                    if (step.Kind == WindowsStepKind.TimeLimitBegin && MacroTimeLimitSpec.Parse(step.Text).Error() is { } timeError) return timeError;
                    foreach (string name in refs) if (!available.Contains(name)) return $"'{name}' değeri bu noktada yok";
                }
                if (step.Kind is WindowsStepKind.IfBegin or WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin || isWhileBegin) {
                    if (stack.Count >= 3) return step.Kind == WindowsStepKind.IfBegin ? "Eğer en çok 3 düzey olabilir." : "Gruplar en çok 3 düzey iç içe olabilir.";
                    // A time group is not a scope unless skipped: active outputs stay available afterwards, skipped outputs do not leak.
                    var pushKind = isWhileBegin ? WindowsStepKind.LoopBegin : step.Kind;
                    stack.Push((pushKind, step.Kind == WindowsStepKind.TimeLimitBegin && !step.Skip ? available : new(available, StringComparer.Ordinal), false, isWhileBegin));
                }
                if (step.Kind == WindowsStepKind.LoopBegin) { available.Add("sıra"); available.Add(ItemName(step.Output)); }
                if (isWhileBegin) { available.Add("sıra"); }
                if (!string.IsNullOrEmpty(step.Output)) {
                    if (!MacroValues.ValidName(step.Output) || !all.Add(step.Output)) return "Değer adı geçersiz veya yinelenmiş.";
                    if (!step.Skip) available.Add(step.Output);
                    if (MacroBlock5.ExtraOutput(step) is { } secondsName) {
                        if (!MacroValues.ValidName(secondsName) || !all.Add(secondsName)) return "Değer adı geçersiz veya yinelenmiş.";
                        if (!step.Skip) available.Add(secondsName);
                    }
                    if (MacroBlock4B.IsPageInfo(step)) {
                        string extra = MacroBlock4B.AddressName(step.Output);
                        if (!MacroValues.ValidName(extra) || !all.Add(extra)) return "Değer adı geçersiz veya yinelenmiş.";
                        if (!step.Skip) available.Add(extra);
                    }
                }
                if (MacroBlock5.DefinedName(step) is { } definedName) {
                    if (!MacroBlock5.NameOk(definedName)) return "Değer adı geçersiz veya hazır değer adı: " + definedName;
                    if (!step.Skip) available.Add(definedName);
                }
            }
            if (stack.Count != 0) return stack.Peek().Kind == WindowsStepKind.IfBegin ? "Eğer grubu dengesiz." : "Grup dengesiz.";
            return MacroBlock4.LoopBudgetError(steps);
        } catch (Exception ex) when (ex is JsonException or InvalidDataException) { return ex.Message; }
    }
    internal static IReadOnlyList<string> AvailableAt(IEnumerable<WindowsMacroStep> source, int index) {
        var values = new HashSet<string>(MacroValues.Builtins, StringComparer.Ordinal);
        var parents = new Stack<(WindowsStepKind Kind, HashSet<string> Parent)>();
        foreach (var step in source.Take(index)) {
            if (step.Kind is WindowsStepKind.IfBegin or WindowsStepKind.LoopBegin || MacroBlock6C.IsWhileBegin(step)) parents.Push((MacroBlock6C.IsWhileBegin(step) ? WindowsStepKind.LoopBegin : step.Kind, new(values, StringComparer.Ordinal)));
            else if (step.Kind == WindowsStepKind.TimeLimitBegin) parents.Push((step.Kind, step.Skip ? new(values, StringComparer.Ordinal) : values));
            else if (step.Kind == WindowsStepKind.Else && parents.Count > 0 && parents.Peek().Kind == WindowsStepKind.IfBegin) values = new(parents.Peek().Parent, StringComparer.Ordinal);
            else if ((step.Kind is WindowsStepKind.EndIf or WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitEnd || MacroBlock6C.IsWhileEnd(step)) && parents.Count > 0) values = parents.Pop().Parent;
            if (step.Kind == WindowsStepKind.LoopBegin) { values.Add("sıra"); values.Add(ItemName(step.Output)); }
            if (MacroBlock6C.IsWhileBegin(step)) { values.Add("sıra"); }
            if (!step.Skip && !string.IsNullOrEmpty(step.Output)) { values.Add(step.Output); if (MacroBlock4B.IsPageInfo(step)) values.Add(MacroBlock4B.AddressName(step.Output)); if (MacroBlock5.ExtraOutput(step) is { } secondsName) values.Add(secondsName); }
            if (!step.Skip && MacroBlock5.DefinedName(step) is { } definedName) values.Add(definedName);
        }
        return values.ToArray();
    }
    internal static string NextOutput(IEnumerable<WindowsMacroStep> steps, string prefix) {
        var names = steps.SelectMany(s => MacroBlock4B.IsPageInfo(s) && !string.IsNullOrEmpty(s.Output) ? new[] { s.Output, MacroBlock4B.AddressName(s.Output) } : MacroBlock5.ExtraOutput(s) is { } sec ? new[] { s.Output, sec } : new[] { s.Output }).ToHashSet(); int n = 1;
        while (names.Contains(prefix + n)) n++;
        return prefix + n;
    }
}
