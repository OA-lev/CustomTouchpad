using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace CustomTouchpad;

// blok-5 A: değer atama/artırma, hesap, kronometre, sistem bilgisi değerleri, makro çağırma.
internal interface ISystemInfo { string Battery(); string Charging(); string Network(); string Foreground(); }
internal interface IMacroSystemInfoHost { ISystemInfo SystemInfo { get; } }
internal interface IMacroStopwatchHost { MacroStopwatchService Stopwatches { get; } }
internal interface IMacroLibrary { AutomationMacroDefinition? Find(string id); }
internal sealed class DelegateMacroLibrary(Func<string, AutomationMacroDefinition?> find) : IMacroLibrary { public AutomationMacroDefinition? Find(string id) => find(id); }
// Çağrılan makroya geçen bağlam: derinlik, çağrı zinciri (makro kimlikleri) ve kopyalanacak değerler.
internal sealed record MacroCallContext(int Depth, IReadOnlyList<string> Chain, IReadOnlyDictionary<string, string> Values);

internal sealed class RealSystemInfo : ISystemInfo
{
    internal static readonly RealSystemInfo Instance = new();
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte AcLine, BatteryFlag, BatteryPercent, SystemFlag; public int LifeTime, FullLifeTime; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint id);
    private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder text, int max);
    private static string ReadClassName(IntPtr h) {
        var sb = new StringBuilder(256);
        return GetClassName(h, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }
    private static IReadOnlyList<(uint Pid, string ClassName)> ReadChildWindows(IntPtr parent) {
        var list = new List<(uint, string)>();
        EnumChildWindows(parent, (child, _) => {
            GetWindowThreadProcessId(child, out uint cpid);
            list.Add((cpid, ReadClassName(child)));
            return list.Count < 128;
        }, IntPtr.Zero);
        return list;
    }
    internal static uint ResolveForegroundPid(uint topPid, string windowClass, Func<IEnumerable<(uint Pid, string ClassName)>> children) {
        if (!windowClass.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase)) return topPid;
        uint fallback = 0;
        foreach (var (pid, cls) in children()) {
            if (pid == 0 || pid == topPid) continue;
            if (cls.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase)) return pid;
            if (fallback == 0) fallback = pid;
        }
        return fallback != 0 ? fallback : topPid;
    }
    public string Battery() {
        if (!GetSystemPowerStatus(out var s)) throw new InvalidDataException("Could not read battery status");
        return (s.BatteryFlag & 128) != 0 || s.BatteryPercent > 100 ? "yok" : s.BatteryPercent.ToString(CultureInfo.InvariantCulture);
    }
    public string Charging() {
        if (!GetSystemPowerStatus(out var s)) throw new InvalidDataException("Could not read charging status");
        return s.AcLine == 1 ? "evet" : "hayır";
    }
    // İnternet erişimi iddia edilmez: yalnız en az bir açık (Up) ağ arayüzü var mı.
    public string Network() {
        try {
            return NetworkInterface.GetIsNetworkAvailable() && NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)) ? "bağlı" : "bağlı değil";
        } catch (NetworkInformationException) { return "bağlı değil"; }
    }
    public string Foreground() {
        try {
            IntPtr hwnd = Win32SharedNative.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) throw new InvalidDataException("Could not read foreground window");
            GetWindowThreadProcessId(hwnd, out uint topPid);
            if (topPid == 0) throw new InvalidDataException("Could not read foreground window");
            uint pid = ResolveForegroundPid(topPid, ReadClassName(hwnd), () => ReadChildWindows(hwnd));
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { throw new InvalidDataException("Could not read foreground window"); }
    }
}

// Adlı kronometreler yalnız N çalışırken yaşar; makrolar arası ortaktır.
internal sealed class MacroStopwatchService
{
    internal static readonly MacroStopwatchService Shared = new(() => DateTime.UtcNow);
    private sealed record State(DateTime? Since, TimeSpan Accumulated);
    private readonly object _sync = new();
    private readonly Dictionary<string, State> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTime> _now;
    internal MacroStopwatchService(Func<DateTime> now) => _now = now;
    private static string Norm(string name) => name.Trim().Length == 0 ? throw new InvalidDataException("Stopwatch name is missing.") : name.Trim();
    private TimeSpan Elapsed(State s) => s.Accumulated + (s.Since is { } since ? Max(_now() - since) : TimeSpan.Zero);
    private static TimeSpan Max(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : t;
    internal void Start(string name) {
        name = Norm(name);
        lock (_sync) {
            if (!_items.TryGetValue(name, out var s)) { if (_items.Count >= 32) throw new InvalidDataException("Maximum of 32 stopwatches allowed."); _items[name] = new(_now(), TimeSpan.Zero); }
            else if (s.Since == null) _items[name] = s with { Since = _now() };
        }
    }
    internal TimeSpan Stop(string name) {
        name = Norm(name);
        lock (_sync) {
            if (!_items.TryGetValue(name, out var s)) throw new InvalidDataException($"Stopwatch '{name}' does not exist; start it first.");
            var total = Elapsed(s); _items[name] = new(null, total); return total;
        }
    }
    internal TimeSpan Read(string name) {
        name = Norm(name);
        lock (_sync) { return _items.TryGetValue(name, out var s) ? Elapsed(s) : throw new InvalidDataException($"Stopwatch '{name}' does not exist; start it first."); }
    }
    internal bool Reset(string name) { lock (_sync) return _items.Remove(Norm(name)); }
    internal void Clear() { lock (_sync) _items.Clear(); }
    internal static string Format(TimeSpan t) { long sec = (long)Math.Floor(t.TotalSeconds); return $"{sec / 60:00}:{sec % 60:00}"; }
}

internal static class MacroBlock5
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    internal static readonly string[] SystemValues = { "pil", "şarjda", "ağ", "öndeki" };
    internal static readonly string[] StopwatchActions = { "başlat", "durdur", "sıfırla", "oku" };
    private static SystemCommandParam P(string id, string label, string kind = "text", bool required = false, string[]? choices = null) => new(id, label, kind, required, choices);
    private static SystemCommandInfo C(string id, string cat, string title, string description, params SystemCommandParam[] p) => new(id, cat, title, description, p);
    internal static readonly SystemCommandInfo[] Commands = {
        C("var.set", "Variables", "Set variable", "Creates or updates a variable for use in later steps as {{name}}.", P("name", "Variable name", "text", true), P("value", "Value")),
        C("var.add", "Variables", "Adjust counter", "Adds a number to a variable (use negative values to subtract; starts at 0 if unset).", P("name", "Variable name", "text", true), P("amount", "Amount (default 1)")),
        C("math.eval", "Variables", "Calculate", "Evaluates an arithmetic expression (+ - * / % parentheses) using numbers and {{variables}}.", P("expression", "Expression", "text", true)),
        C("stopwatch", "Timing", "Stopwatch", "Starts, stops, resets, or reads a named stopwatch. Only 'read' and 'stop' output a duration variable.", P("name", "Name", "text", true), P("action", "Action", "choice", true, StopwatchActions)),
        C("macro.run", "Flow", "Run another macro", "Runs another saved macro as a sub-step and writes its outcome to a variable.", P("macroId", "Macro", "macro", true))
    };
    internal static bool Handles(string id) => Commands.Any(c => c.Id == id);
    internal static string? OutputPrefix(string id) => id switch { "math.eval" => "sonuç", "stopwatch" => "süre", "macro.run" => "sonuç", _ => null };

    // ---- değer adı / akış yardımcıları ----
    internal static bool NameOk(string name) => MacroValues.ValidName(name) && name is not ("öğe" or "sıra");
    // var.set / var.add adımının tanımladığı değer adı (akış doğrulaması ve çipler için).
    internal static string? DefinedName(string text) => SystemCommandCall.TryParse(text, out var c, out _) && c.Id is "var.set" or "var.add" ? c.Args.GetValueOrDefault("name", "") : null;
    internal static string? DefinedName(AutomationStep step) => step.Kind == WindowsStepKind.SystemCommand && DefinedName(step.Text) is { Length: > 0 } n ? n : null;
    internal static string? DefinedName(WindowsMacroStep step) => step.Kind == WindowsStepKind.SystemCommand && DefinedName(step.Text) is { Length: > 0 } n ? n : null;
    private static string? StopwatchReadOutput(string text, string? output) => SystemCommandCall.TryParse(text, out var c, out _) && c.Id == "stopwatch"
        && c.Args.GetValueOrDefault("action", "") is "oku" or "durdur" && !string.IsNullOrEmpty(output) ? output + "_sn" : null;
    // Kronometre oku/durdur ikinci değeri: "<ad>_sn" (saniye sayısı).
    internal static string? ExtraOutput(AutomationStep step) => step.Kind == WindowsStepKind.SystemCommand ? StopwatchReadOutput(step.Text, step.Output) : null;
    internal static string? ExtraOutput(WindowsMacroStep step) => step.Kind == WindowsStepKind.SystemCommand ? StopwatchReadOutput(step.Text, step.Output) : null;

    internal static string? Validation(SystemCommandCall call) {
        string A(string key) => call.Args.GetValueOrDefault(key, "");
        switch (call.Id) {
            case "var.set": case "var.add":
                if (!NameOk(A("name"))) return "Invalid or reserved variable name: " + A("name");
                return null;
            case "macro.run":
                if (A("macroId").Contains("{{", StringComparison.Ordinal)) return "Macro selection cannot be a variable.";
                return null;
        }
        return null;
    }

    // ---- sayılar ----
    internal static bool TryNumber(string text, out double number) {
        number = 0; string s = text.Trim();
        if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^[+-]?[1-9]\d{0,2}(\.\d{3})+(,\d+)?$")) s = s.Replace(".", "").Replace(',', '.');
        else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^[+-]?\d+([.,]\d+)?$")) s = s.Replace(',', '.');
        else return false;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
    }
    internal static string FormatNumber(double value) {
        if (!double.IsFinite(value)) throw new InvalidDataException("Result is not a finite number or is too large.");
        value = Math.Round(value, 10); if (value == 0) value = 0;
        return value.ToString("0.##########", Turkish);
    }

    // ---- hesap: kendi küçük ayrıştırıcı (eval/Roslyn/DataTable yok) ----
    internal static double Eval(string expression) {
        if (expression.Length > 256) throw new InvalidDataException("Expression is too long.");
        var p = new Parser(expression); double v = p.Expr(0); p.End();
        if (!double.IsFinite(v)) throw new InvalidDataException("Result is not a finite number or is too large.");
        return v;
    }
    private sealed class Parser(string s)
    {
        private int _i;
        private void Skip() { while (_i < s.Length && char.IsWhiteSpace(s[_i])) _i++; }
        private char Peek() { Skip(); return _i < s.Length ? s[_i] : '\0'; }
        internal void End() { if (Peek() != '\0') throw Bad(Peek()); }
        private static InvalidDataException Bad(char c) => c == '\0' ? new("Expression is missing or invalid (values must be numbers).") : new($"Invalid character in expression: {c}");
        internal double Expr(int depth) {
            if (depth > 50) throw new InvalidDataException("Expression is nested too deeply.");
            double v = Term(depth);
            while (Peek() is '+' or '-') { char op = s[_i++]; double r = Term(depth); v = op == '+' ? v + r : v - r; }
            return v;
        }
        private double Term(int depth) {
            double v = Unary(depth);
            while (Peek() is '*' or '/' or '%') {
                char op = s[_i++]; double r = Unary(depth);
                if (op != '*' && r == 0) throw new InvalidDataException("Division by zero.");
                v = op == '*' ? v * r : op == '/' ? v / r : v % r;
            }
            return v;
        }
        private double Unary(int depth) {
            if (Peek() == '-') { _i++; return -Unary(depth + 1); }
            if (Peek() == '(') { _i++; double v = Expr(depth + 1); if (Peek() != ')') throw Bad(Peek()); _i++; return v; }
            char c = Peek(); if (!char.IsAsciiDigit(c)) throw Bad(c);
            int start = _i; while (_i < s.Length && char.IsAsciiDigit(s[_i])) _i++;
            while (_i + 1 < s.Length && s[_i] is ',' or '.' && char.IsAsciiDigit(s[_i + 1])) { _i++; while (_i < s.Length && char.IsAsciiDigit(s[_i])) _i++; }
            string tokenText = s[start.._i];
            if (!TryNumber(tokenText, out double parsed)) throw new InvalidDataException($"Invalid number in expression: {tokenText}");
            return parsed;
        }
    }

    // ---- yerel komutlar (macro.run çalıştırıcıda) ----
    internal static Task<AutomationActionResult> Execute(AutomationStep step, SystemCommandCall c, MacroValues values, IMacroLocalHost host, CancellationToken token) {
        if (SystemCommandRegistry.Validate(c) is { } error) throw new InvalidDataException(error);
        string A(string key, string fallback = "") => c.Args.GetValueOrDefault(key, fallback) is { Length: > 0 } v ? v : fallback;
        token.ThrowIfCancellationRequested();
        switch (c.Id) {
            case "var.set": values.Set(A("name"), A("value")); return Done("Variable set: " + A("name"));
            case "var.add": {
                string name = A("name"); double current = 0;
                if (values.TryGetValue(name, out var old) && !TryNumber(old, out current)) throw new InvalidDataException($"'{name}' is not a number.");
                if (!TryNumber(A("amount", "1"), out double amount)) throw new InvalidDataException("Amount is not a number.");
                string result = FormatNumber(current + amount); values.Set(name, result); return Done($"{name} = {result}");
            }
            case "math.eval": {
                if (!MacroValues.ValidName(step.Output ?? "")) throw new InvalidDataException("Output variable name is missing or invalid.");
                string result = FormatNumber(Eval(A("expression"))); values.Set(step.Output!, result);
                return Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "Calculated.") { Value = result });
            }
            case "stopwatch": {
                var watches = (host as IMacroStopwatchHost)?.Stopwatches ?? throw new InvalidDataException("Stopwatches are not supported in this environment.");
                string name = A("name"), action = A("action");
                switch (action) {
                    case "başlat": watches.Start(name); return Done("Stopwatch started: " + name.Trim());
                    case "sıfırla": return Done(watches.Reset(name) ? "Stopwatch reset: " + name.Trim() : "No matching stopwatch.");
                    case "oku": case "durdur": {
                        if (!MacroValues.ValidName(step.Output ?? "") || !MacroValues.ValidName(step.Output + "_sn")) throw new InvalidDataException("Output variable name is missing or invalid.");
                        var t = action == "durdur" ? watches.Stop(name) : watches.Read(name);
                        string text = MacroStopwatchService.Format(t);
                        values.Set(step.Output!, text); values.Set(step.Output + "_sn", ((long)Math.Floor(t.TotalSeconds)).ToString(CultureInfo.InvariantCulture));
                        return Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "Stopwatch: " + text) { Value = text });
                    }
                    default: throw new InvalidDataException("Invalid stopwatch action.");
                }
            }
            case "macro.run": throw new InvalidDataException("Running another macro is only available inside the macro runner.");
            default: throw new InvalidDataException("Local command not found.");
        }
        static Task<AutomationActionResult> Done(string message) => Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, message));
    }

    // ---- makro çağırma ----
    // Koşu başlamadan: döngüsel çağrı (A→B→A) ve 3'ten derin zincir reddedilir.
    internal static string? CallGraphError(AutomationMacroDefinition definition, IMacroLibrary? library) => Visit(definition, new List<string> { definition.Id }, library);
    private static string? Visit(AutomationMacroDefinition def, List<string> chain, IMacroLibrary? library) {
        foreach (var step in def.Steps) {
            if (step.Skip || step.Kind != WindowsStepKind.SystemCommand || !SystemCommandCall.TryParse(step.Text, out var call, out _) || call.Id != "macro.run") continue;
            string id = call.Args.GetValueOrDefault("macroId", "");
            if (chain.Contains(id)) return "Macro calls itself recursively.";
            if (chain.Count > 3) return "Macro calls can be nested at most 3 levels deep.";
            if (library?.Find(id) is not { } callee) continue;
            chain.Add(id); var error = Visit(callee, chain, library); chain.RemoveAt(chain.Count - 1);
            if (error != null) return error;
        }
        return null;
    }

    internal static async Task<AutomationActionResult> RunMacro(AutomationStep step, SystemCommandCall c, MacroValues values, IAutomationDriver driver, IMacroLocalHost host,
        IMacroLibrary? library, MacroCallContext context, Func<bool> canRun, Action<string> emit, CancellationToken token) {
        if (SystemCommandRegistry.Validate(c) is { } error) throw new InvalidDataException(error);
        string id = c.Args.GetValueOrDefault("macroId", "");
        if (context.Chain.Contains(id)) throw new InvalidDataException("Macro calls itself recursively.");
        if (context.Depth >= 3) throw new InvalidDataException("Macro calls can be nested at most 3 levels deep.");
        if (library == null) throw new InvalidDataException("Calling another macro is not available in this environment.");
        var callee = library.Find(id) ?? throw new InvalidDataException("Target macro not found.");
        AutomationMacroStore.Validate(callee, values.UserValues().Keys);
        var calleeCopy = AutomationMapping.Copy(callee);
        calleeCopy.InheritedVariables = new HashSet<string>(values.UserValues().Keys, StringComparer.Ordinal);
        if (!calleeCopy.IsReady) throw new InvalidDataException("Called macro is not ready: " + callee.Name);
        if (calleeCopy.Target.Technology != driver.Technology) throw new InvalidDataException("Called macro uses a different automation engine: " + callee.Name);
        if (!string.IsNullOrEmpty(step.Output) && !MacroValues.ValidName(step.Output)) throw new InvalidDataException("Invalid output variable name.");
        token.ThrowIfCancellationRequested();
        MacroTrace.Info("step", "macro.call", $"macro call: {callee.Name} started", new { depth = context.Depth + 1 });
        emit($"macro call: {callee.Name} started");
        var child = new MacroCallContext(context.Depth + 1, context.Chain.Append(id).ToArray(), values.UserValues());
        var result = await AutomationMacroRunner.ExecuteAsync(driver, calleeCopy, canRun, emit, token, null, host, library, child).ConfigureAwait(false);
        MacroTrace.Info("step", "macro.call", $"macro call: {callee.Name} finished", new { status = result.Status.ToString() });
        emit($"macro call: {callee.Name} finished ({result.Status})");
        bool subMacroTimedOut = result.Status == AutomationStatus.Stopped && result.StopReason == MacroStopReason.TimeLimitExpired;
        string text = subMacroTimedOut ? "başarısız" : result.Status switch {
            // Uncertain = sent but not read back (e.g. Ctrl+S); that is a completed call, not a failure.
            AutomationStatus.Verified or AutomationStatus.Dispatched or AutomationStatus.Uncertain => "tamam",
            AutomationStatus.Stopped or AutomationStatus.Cancelled => "durdu",
            _ => "başarısız"
        };
        if (!string.IsNullOrEmpty(step.Output)) values.Set(step.Output, text);
        // İptal ve komut modu kapanması çağırana da yayılır; bilerek durdurma (Stopped) çağıranı durdurmaz, sonuç değerinden okunur.
        // Süre grubu zaman aşımı (TimeLimitExpired) çağıranı başarısızlık olarak durdurur.
        if (result.Status == AutomationStatus.Cancelled) return new(AutomationStatus.Cancelled, $"Called macro stopped: {callee.Name}");
        if (subMacroTimedOut) return new(AutomationStatus.Failed, $"Called macro timed out: {callee.Name}: {result.Message}") { StopReason = MacroStopReason.TimeLimitExpired };
        if (text == "başarısız") return new(AutomationStatus.Failed, $"Called macro failed: {callee.Name}: {result.Message}");
        return new(AutomationStatus.Verified, $"Called macro: {callee.Name} ({text})") { Value = text };
    }
}
