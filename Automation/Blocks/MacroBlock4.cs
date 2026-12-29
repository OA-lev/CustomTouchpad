using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CustomTouchpad;

// blok-4 A: döngü/süre grupları için JSON tanımları, metin ve zaman blokları, pano saklama, dosya bekleme, zamanlayıcı.
internal sealed record MacroLoopSpec(string kind, int count = 0, string source = "", string value = "", string folder = "", string pattern = "")
{
    internal const int MaxRounds = 500, MaxSteps = 5000;
    internal static MacroLoopSpec Parse(string text) {
        try { return JsonSerializer.Deserialize<MacroLoopSpec>(text) ?? throw new InvalidDataException("Loop definition is missing."); }
        catch (JsonException) { throw new InvalidDataException("Could not parse loop definition."); }
    }
    internal string? Error() {
        if (kind == "repeat") return count is < 1 or > 100 ? "Repeat count must be 1–100." : null;
        if (kind != "forEach") return "Unsupported loop type.";
        if (source == "lines") return !string.IsNullOrWhiteSpace(value) && !value.Contains('{') && !value.Contains('}') ? null : "Source variable name is missing.";
        if (source == "files") return string.IsNullOrWhiteSpace(folder) ? "Folder is missing." : null;
        return "Unsupported loop source.";
    }
}

internal sealed record MacroTimeLimitSpec(int seconds)
{
    internal static MacroTimeLimitSpec Parse(string text) {
        try { return JsonSerializer.Deserialize<MacroTimeLimitSpec>(text) ?? throw new InvalidDataException("Time limit definition is missing."); }
        catch (JsonException) { throw new InvalidDataException("Could not parse time limit definition."); }
    }
    internal string? Error() => seconds is < 1 or > 3600 ? "Time limit must be 1–3600 seconds." : null;
}

internal interface IMacroClipboardHost { IClipboardBackend ClipboardBackend { get; } }
internal interface IMacroTimerHost { MacroTimerService Timers { get; } }

// Panonun tüm biçimleri yalnız bu koşunun belleğinde durur; koşu bitince sıfırlanır.
internal sealed class MacroClipboardStash : IDisposable
{
    private Dictionary<string, byte[]>? _formats;
    private IClipboardBackend? _backend;
    private uint _expected; private bool _changedOutside; private bool _restored;
    internal bool Has => _formats != null;
    internal void Save(IClipboardBackend backend) {
        Wipe();
        if (!backend.TryRead(out var formats, out string error)) {
            if (!error.StartsWith("Panoda desteklenen", StringComparison.Ordinal) && !error.StartsWith("No supported", StringComparison.Ordinal)) throw new InvalidDataException("Could not save clipboard: " + error);
            formats = new(StringComparer.OrdinalIgnoreCase);
        }
        if (formats.Values.Sum(b => (long)b.Length) > ClipboardSlotService.SlotLimitBytes) throw new InvalidDataException("Clipboard content exceeds the 32 MB limit; not saved.");
        _formats = formats.ToDictionary(k => k.Key, v => (byte[])v.Value.Clone(), StringComparer.OrdinalIgnoreCase); _backend = backend; _expected = backend.SequenceNumber; _changedOutside = false; _restored = false;
    }
    // The macro's own clipboard writes are explained; anything else changes the sequence number unexplained.
    internal void BeforeOwnWrite(IClipboardBackend backend) { if (_formats != null && backend.SequenceNumber != _expected) _changedOutside = true; }
    internal void AfterOwnWrite(IClipboardBackend backend) { if (_formats != null) _expected = backend.SequenceNumber; }
    internal AutomationActionResult Restore(IClipboardBackend backend) {
        if (_formats == null) throw new InvalidDataException("No saved clipboard found; run 'Save Windows Clipboard' first.");
        if (_changedOutside || backend.SequenceNumber != _expected) { _restored = true; return new(AutomationStatus.Verified, "Clipboard changed in the meantime; not restored."); }
        if (_formats.Count == 0) { _restored = true; return new(AutomationStatus.Verified, "Saved clipboard was empty; nothing to restore."); }
        var copy = _formats.ToDictionary(k => k.Key, v => (byte[])v.Value.Clone(), StringComparer.OrdinalIgnoreCase);
        if (!backend.TryWrite(copy, out string error)) throw new IOException("Could not restore clipboard: " + error);
        _expected = backend.SequenceNumber;
        _restored = true;
        return new(AutomationStatus.Verified, "Clipboard restored.", true);
    }
    internal void TryRestoreOnAbort() {
        if (_formats == null || _restored || _backend == null) return;
        if (_changedOutside || _backend.SequenceNumber != _expected || _formats.Count == 0) { _restored = true; return; }
        try {
            var copy = _formats.ToDictionary(k => k.Key, v => (byte[])v.Value.Clone(), StringComparer.OrdinalIgnoreCase);
            if (_backend.TryWrite(copy, out _)) {
                _expected = _backend.SequenceNumber;
                MacroTrace.Info("clipboard", "stash.abort-restore", "Saved clipboard restored after macro ended early.");
            } else {
                MacroTrace.Warn("clipboard", "stash.abort-restore", "Could not restore saved clipboard after macro ended early.");
            }
        } catch (Exception ex) {
            MacroTrace.Warn("clipboard", "stash.abort-restore", "Exception while restoring saved clipboard on abort.", error: ex);
        } finally {
            _restored = true;
        }
    }
    private void Wipe() { if (_formats != null) foreach (var bytes in _formats.Values) Array.Clear(bytes); _formats = null; _backend = null; _restored = false; }
    public void Dispose() => Wipe();
}

internal static class MacroClipboardStashContext
{
    private static readonly AsyncLocal<MacroClipboardStash?> Current = new();
    internal static IDisposable Use(MacroClipboardStash stash)
    {
        var previous = Current.Value;
        Current.Value = stash;
        return new Scope(previous);
    }
    internal static void BeforeOwnWrite(IClipboardBackend backend) => Current.Value?.BeforeOwnWrite(backend);
    internal static void AfterOwnWrite(IClipboardBackend backend) => Current.Value?.AfterOwnWrite(backend);
    private sealed class Scope(MacroClipboardStash? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}

internal sealed class MacroTimerService
{
    internal sealed record Entry(string Name, DateTime Due, string Message, bool Sound, int Minutes = 0);
    private readonly object _sync = new();
    private readonly Dictionary<string, (Entry Entry, IDisposable Timer)> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTime> _now; private readonly Func<TimeSpan, Action, IDisposable> _schedule; private readonly Action<Entry> _elapsed;
    internal MacroTimerService(Func<DateTime> now, Func<TimeSpan, Action, IDisposable> schedule, Action<Entry> elapsed) { _now = now; _schedule = schedule; _elapsed = elapsed; }
    internal static IDisposable RealSchedule(TimeSpan due, Action callback) => new System.Threading.Timer(_ => callback(), null, due, Timeout.InfiniteTimeSpan);
    internal static string NormalName(string name) => name.Trim();
    internal Entry Start(string name, int minutes, string message, bool sound) {
        name = NormalName(name);
        if (name.Length == 0) throw new InvalidDataException("Timer name is missing.");
        var due = TimeSpan.FromMinutes(minutes);
        lock (_sync) {
            if (_items.Remove(name, out var old)) old.Timer.Dispose();
            if (_items.Count >= 32) throw new InvalidDataException("At most 32 timers can run at once.");
            var entry = new Entry(name, _now() + due, message, sound, minutes);
            IDisposable? timer = null;
            timer = _schedule(due, () => Fire(entry));
            _items[name] = (entry, timer);
            return entry;
        }
    }
    private void Fire(Entry entry) {
        lock (_sync) {
            if (!_items.TryGetValue(entry.Name, out var current) || !ReferenceEquals(current.Entry, entry)) return;
            _items.Remove(entry.Name); current.Timer.Dispose();
        }
        MacroTrace.Info("step", "timer.elapsed", "Timer elapsed.", new { name = entry.Name, minutes = entry.Minutes });
        try { _elapsed(entry); } catch (Exception ex) { MacroTrace.Error("step", "timer.elapsed", "Could not display timer notification.", new { entry.Name }, ex); }
    }
    internal bool Cancel(string name) {
        lock (_sync) { if (!_items.Remove(NormalName(name), out var old)) return false; old.Timer.Dispose(); return true; }
    }
    internal TimeSpan? Remaining(string name) {
        lock (_sync) {
            if (!_items.TryGetValue(NormalName(name), out var item)) return null;
            var left = item.Entry.Due - _now(); return left < TimeSpan.Zero ? TimeSpan.Zero : left;
        }
    }
    internal IReadOnlyList<(Entry Entry, TimeSpan Left)> List() {
        lock (_sync) { var now = _now(); return _items.Values.Select(i => (i.Entry, Max(i.Entry.Due - now))).OrderBy(i => i.Item2).ToArray(); }
    }
    private static TimeSpan Max(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;
    internal void CancelAll() { lock (_sync) { foreach (var item in _items.Values) item.Timer.Dispose(); _items.Clear(); } }
    internal static string Describe(TimeSpan left) => left.TotalMinutes >= 1 ? $"{Math.Ceiling(left.TotalMinutes):0} min" : $"{Math.Ceiling(left.TotalSeconds):0} s";
}

internal static class MacroBlock4
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static SystemCommandParam P(string id, string label, string kind = "text", bool required = false, string[]? choices = null, int min = 0, int max = 100) => new(id, label, kind, required, choices, min, max);
    private static SystemCommandInfo C(string id, string cat, string title, string description, params SystemCommandParam[] p) => new(id, cat, title, description, p);
    private static readonly string[] YesNo = { "evet", "hayır" };
    internal static readonly string[] DateFormats = { "dd.MM.yyyy", "yyyy-MM-dd", "d MMMM yyyy dddd", "HH.mm", "yyyy-MM-dd_HHmm" };
    internal static readonly SystemCommandInfo[] Commands = {
        C("text.replace", "Text", "Find and replace", "Replaces text inside a string or variable and writes the result to a new variable without pressing Ctrl+H.", P("value", "Text"), P("find", "Find", "text", true), P("replace", "Replace with"), P("ignoreCase", "Ignore letter case", "choice", false, YesNo), P("all", "Replace all", "choice", false, YesNo)),
        C("text.toTable", "Text", "Convert text to table", "Converts delimited lines into a tab-separated table ready to paste into Excel.", P("value", "Text"), P("delimiter", "Delimiter", "choice", false, new[] { "otomatik", ";", ",", "sekme", "boşluk" }), P("header", "Header row", "choice", false, YesNo)),
        C("time.format", "Timing", "Format date / time", "Writes today's date/time (plus or minus days) to a text variable using the chosen format.", P("format", "Format", "text", true), P("addDays", "Add days", "int", false, null, -365, 365)),
        C("clipboard.save", "Windows Clipboard", "Save Windows Clipboard", "Temporarily backs up the current Windows Clipboard before the macro modifies it."),
        C("clipboard.restore", "Windows Clipboard", "Restore Windows Clipboard", "Restores the clipboard saved by 'Save Windows Clipboard' (if no other app changed it).", Array.Empty<SystemCommandParam>()),
        C("wait.fileUpdated", "Timing", "Wait until file saved", "Pauses the macro until the selected file is created or modified on disk.", P("path", "File", "file", true), P("seconds", "Timeout (s)", "int", false, null, 1, 120)),
        C("timer.start", "Timing", "Start timer", "Starts a background countdown without blocking the macro and notifies when finished. Links to other timer blocks by 'Name'.", P("name", "Name", "text", true), P("minutes", "Minutes", "int", true, null, 1, 1440), P("message", "Message"), P("sound", "Play sound", "choice", false, YesNo)),
        C("timer.cancel", "Timing", "Cancel timer", "Stops the running background timer with the matching 'Name'.", P("name", "Name", "text", true)),
        C("timer.remaining", "Timing", "Timer remaining (min)", "Writes the remaining minutes of the matching timer to a variable ('yok' if not running).", P("name", "Name", "text", true))
    };
    internal static bool Handles(string id) => Commands.Any(c => c.Id == id);
    internal static string? OutputPrefix(string id) => id switch { "text.replace" => "metin", "text.toTable" => "tablo", "time.format" => "tarih", "timer.remaining" => "kalan", _ => MacroBlock4B.OutputPrefix(id) };

    // ---- metin ----
    internal static string Replace(string value, string find, string replacement, bool ignoreCase, bool all) {
        if (find.Length == 0) throw new InvalidDataException("Search text cannot be empty.");
        var options = ignoreCase ? CompareOptions.IgnoreCase : CompareOptions.Ordinal;
        var compare = Turkish.CompareInfo; var result = new StringBuilder(); int position = 0;
        while (position <= value.Length) {
            int at = compare.IndexOf(value.AsSpan(position), find, options, out int length);
            if (at < 0 || length == 0) break;
            result.Append(value, position, at).Append(replacement); position += at + length;
            if (!all) break;
        }
        return result.Append(value, position, value.Length - position).ToString();
    }

    private static List<List<string>> ParseDelimited(string text, char delimiter, bool collapseSpaces) {
        var rows = new List<List<string>>(); var row = new List<string>(); var field = new StringBuilder();
        bool quoted = false, started = false;
        void EndField() { row.Add(field.ToString()); field.Clear(); started = false; }
        void EndRow() { EndField(); if (row.Count > 1 || row[0].Length > 0) rows.Add(row); row = new(); }
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        for (int i = 0; i < text.Length; i++) {
            char c = text[i];
            if (quoted) {
                if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; } else quoted = false; }
                else field.Append(c);
            } else if (c == '"' && !started) { quoted = true; started = true; }
            else if (c == delimiter) {
                if (collapseSpaces) { while (i + 1 < text.Length && text[i + 1] == delimiter) i++; if (field.Length == 0 && row.Count == 0 && !started) continue; }
                EndField();
            }
            else if (c == '\n') EndRow();
            else { field.Append(c); started = true; }
        }
        if (field.Length > 0 || row.Count > 0 || quoted) EndRow();
        if (collapseSpaces) foreach (var r in rows) while (r.Count > 1 && r[^1].Length == 0) r.RemoveAt(r.Count - 1);
        return rows;
    }
    internal static char DetectDelimiter(string text) {
        char best = '\t'; int bestFrequency = 0, bestColumns = 0;
        foreach (char candidate in new[] { '\t', ';', ',' }) {
            var rows = ParseDelimited(text, candidate, false).Take(20).ToList();
            if (rows.Count == 0) continue;
            var group = rows.GroupBy(r => r.Count).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First();
            if (group.Key < 2) continue;
            if (group.Count() > bestFrequency || group.Count() == bestFrequency && group.Key > bestColumns) { best = candidate; bestFrequency = group.Count(); bestColumns = group.Key; }
        }
        return bestFrequency == 0 ? ' ' : best;
    }
    internal static string ToTable(string text, string delimiter, bool header) {
        char d = delimiter switch { ";" => ';', "," => ',', "sekme" => '\t', "boşluk" => ' ', _ => DetectDelimiter(text) };
        var rows = ParseDelimited(text, d, d == ' ');
        if (rows.Count == 0) return "";
        int width = header ? rows[0].Count : rows.Max(r => r.Count);
        string Clean(string value) => Regex.Replace(value, @"[\t\r\n]+", " ");
        return string.Join("\n", rows.Select(r => string.Join("\t", r.Concat(Enumerable.Repeat("", Math.Max(0, width - r.Count))).Select(Clean))));
    }
    internal static string Preview(string table) => string.Join("\n", table.Split('\n').Take(3));

    // ---- zaman ----
    internal static string FormatTime(DateTime now, string format, int addDays) {
        if (string.IsNullOrWhiteSpace(format) || format.Length > 64) throw new InvalidDataException("Invalid date format.");
        if (addDays is < -365 or > 365) throw new InvalidDataException("Add days must be between -365 and 365.");
        try { return now.AddDays(addDays).ToString(format.Length == 1 ? "%" + format : format, Turkish); }
        catch (FormatException) { throw new InvalidDataException("Invalid date format."); }
    }

    // ---- döngü: dosya listesi ----
    internal static string[] ListFiles(string folder, string pattern) {
        string dir = MacroFileSystem.FullPath(folder); if (pattern.Length == 0) pattern = "*";
        if (pattern.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) throw new InvalidDataException("Pattern must contain only a file name.");
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("Folder not found.");
        return Directory.EnumerateFiles(dir, pattern).Select(p => new FileInfo(p))
            .Where(f => f.Length > 0 && !new[] { ".crdownload", ".part", ".tmp" }.Contains(f.Extension, StringComparer.OrdinalIgnoreCase))
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.FullName, StringComparer.Ordinal).Select(f => f.FullName).ToArray();
    }
    internal static string[] Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();

    // Per-round step cost of every loop (nested repeat counted; nested forEach counted once). Key = LoopBegin index.
    internal static Dictionary<int, long> LoopBodyCosts(IReadOnlyList<AutomationStep> steps) {
        var costs = new Dictionary<int, long>(); var stack = new Stack<(int Index, long Sum)>();
        for (int i = 0; i < steps.Count; i++) {
            var kind = steps[i].Kind;
            if (kind == WindowsStepKind.LoopBegin) stack.Push((i, 0));
            else if (kind == WindowsStepKind.LoopEnd && stack.Count > 0) {
                var frame = stack.Pop(); costs[frame.Index] = frame.Sum;
                long multiplier = 1;
                try { var spec = MacroLoopSpec.Parse(steps[frame.Index].Text); if (spec.kind == "repeat") multiplier = Math.Max(1, spec.count); } catch (InvalidDataException) { }
                if (stack.Count > 0) { var parent = stack.Pop(); stack.Push((parent.Index, parent.Sum + multiplier * Math.Max(1, frame.Sum))); }
            }
            else if (!MacroFlow.Marker(kind) && stack.Count > 0) { var top = stack.Pop(); stack.Push((top.Index, top.Sum + 1)); }
        }
        return costs;
    }
    internal static string? LoopBudgetError(IReadOnlyList<AutomationStep> steps) {
        if (!steps.Any(s => s.Kind == WindowsStepKind.LoopBegin)) return null;
        var costs = LoopBodyCosts(steps);
        for (int i = 0; i < steps.Count; i++) {
            if (steps[i].Kind != WindowsStepKind.LoopBegin || steps[i].Skip) continue;
            MacroLoopSpec spec; try { spec = MacroLoopSpec.Parse(steps[i].Text); } catch (InvalidDataException) { continue; }
            if (spec.kind == "repeat" && Math.Max(1, costs.GetValueOrDefault(i)) * spec.count > MacroLoopSpec.MaxSteps) return "Loop is too large: steps per round × rounds cannot exceed 5000.";
        }
        return null;
    }

    // ---- yerel komutlar ----
    internal static async Task<AutomationActionResult> Execute(AutomationStep step, SystemCommandCall c, MacroValues values, IMacroLocalHost host, CancellationToken token) {
        if (SystemCommandRegistry.Validate(c) is { } error) throw new InvalidDataException(error);
        string A(string key, string fallback = "") => c.Args.GetValueOrDefault(key, fallback) is { Length: > 0 } v ? v : fallback;
        string? output = null; bool changed = false;
        token.ThrowIfCancellationRequested();
        if (OutputPrefix(c.Id) != null && !MacroValues.ValidName(step.Output ?? "")) throw new InvalidDataException("Output variable name is missing or invalid.");
        try {
            switch (c.Id) {
                case "text.replace": output = Replace(A("value"), A("find"), A("replace"), A("ignoreCase", "evet") == "evet", A("all", "evet") == "evet"); break;
                case "text.toTable": output = ToTable(A("value"), A("delimiter", "otomatik"), A("header", "hayır") == "evet"); break;
                case "time.format": output = FormatTime(values.Clock(), A("format"), int.TryParse(A("addDays"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int days) ? days : 0); break;
                case "clipboard.save": {
                    var backend = (host as IMacroClipboardHost)?.ClipboardBackend ?? throw new InvalidDataException("Saving the clipboard is not supported in this environment.");
                    values.Stash.Save(backend); return new(AutomationStatus.Verified, "Clipboard saved.");
                }
                case "clipboard.restore": {
                    var backend = (host as IMacroClipboardHost)?.ClipboardBackend ?? throw new InvalidDataException("Restoring the clipboard is not supported in this environment.");
                    if (!values.Stash.Has) throw new InvalidDataException("No saved clipboard found; run 'Save Windows Clipboard' first.");
                    changed = true; var result = values.Stash.Restore(backend); changed = result.Sent; return result;
                }
                case "wait.fileUpdated": return await WaitFileUpdated(MacroFileSystem.FullPath(A("path")), int.TryParse(A("seconds"), out int seconds) ? seconds : 10, token).ConfigureAwait(false);
                case "timer.start": {
                    var timers = (host as IMacroTimerHost)?.Timers ?? throw new InvalidDataException("Timers are not supported in this environment.");
                    string name = A("name"); var entry = timers.Start(name, int.Parse(A("minutes"), CultureInfo.InvariantCulture), A("message", "Timer finished: " + name.Trim()), A("sound", "hayır") == "evet");
                    return new(AutomationStatus.Verified, $"Timer started: {entry.Name} ({A("minutes")} min)");
                }
                case "timer.cancel": {
                    var timers = (host as IMacroTimerHost)?.Timers ?? throw new InvalidDataException("Timers are not supported in this environment.");
                    return new(AutomationStatus.Verified, timers.Cancel(A("name")) ? "Timer cancelled." : "No matching timer was running.");
                }
                case "timer.remaining": {
                    var timers = (host as IMacroTimerHost)?.Timers ?? throw new InvalidDataException("Timers are not supported in this environment.");
                    output = timers.Remaining(A("name")) is { } left ? Math.Ceiling(left.TotalMinutes).ToString("0", CultureInfo.InvariantCulture) : "yok"; break;
                }
                default: throw new InvalidDataException("Local command not found.");
            }
            if (output != null) values.Set(step.Output!, output);
            return new(AutomationStatus.Verified, "Done.", changed) { Value = output };
        } catch (Exception ex) when (changed && ex is not WindowsOperationException and not OperationCanceledException) {
            throw new WindowsOperationException("Local action result is uncertain; not retried.", true, ex);
        }
    }

    internal static async Task<AutomationActionResult> WaitFileUpdated(string path, int seconds, CancellationToken token) {
        (bool Exists, DateTime Written, long Length) Read() { var info = new FileInfo(path); return info.Exists ? (true, info.LastWriteTimeUtc, info.Length) : (false, default, 0); }
        var baseline = Read(); var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true) {
            token.ThrowIfCancellationRequested();
            await Task.Delay(50, token).ConfigureAwait(false);
            var now = Read();
            if (now.Exists && (!baseline.Exists || now.Written != baseline.Written || now.Length != baseline.Length)) return new(AutomationStatus.Verified, "File save detected.");
            if (watch.Elapsed.TotalSeconds >= seconds) return new(AutomationStatus.Failed, "File was not saved before timeout.");
        }
    }
}

// Tepsi menüsü: çalışan zamanlayıcıları ve kalan süreyi listeler; tıklayınca iptal sorar.
internal static class MacroTimerMenu
{
    internal static ToolStripMenuItem Create(MacroTimerService service, Func<string, bool>? confirm = null) {
        var root = new ToolStripMenuItem("Timers");
        confirm ??= name => MessageBox.Show($"Cancel timer '{name}'?", "Timer", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        root.DropDownOpening += (_, _) => Fill(root, service, confirm);
        Fill(root, service, confirm);
        return root;
    }
    internal static void Fill(ToolStripMenuItem root, MacroTimerService service, Func<string, bool> confirm) {
        root.DropDownItems.Clear();
        var running = service.List();
        if (running.Count == 0) { root.DropDownItems.Add(new ToolStripMenuItem("No running timers") { Enabled = false }); return; }
        foreach (var (entry, left) in running) {
            string name = entry.Name;
            var item = new ToolStripMenuItem($"{name} — {MacroTimerService.Describe(left)} left");
            item.Click += (_, _) => { if (confirm(name)) service.Cancel(name); };
            root.DropDownItems.Add(item);
        }
    }
}
