using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CustomTouchpad;

public enum TraceLevel { Info, Warn, Error }

// No producer performs file I/O. Only explicit Configure enables persistence.
public static class MacroTrace
{
    private sealed class Context(long id, long attempt = 0) { public long Id = id; public long Attempt = attempt; public string Stage = "admission"; }
    private sealed class Scope(Context? previous) : IDisposable { public void Dispose() => Ambient.Value = previous; }
    private static readonly AsyncLocal<Context?> Ambient = new();
    private static readonly object Sync = new(), Io = new(), Lifecycle = new(), DrainGate = new();
    private static readonly Queue<object> Pending = new();
    private static readonly Queue<string> Recent = new();
    private static readonly List<TraceSubscription> Subscribers = new();
    private static readonly AutoResetEvent Signal = new(false);
    private static readonly HashSet<string> Secrets = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static Thread? _writer;
    private static volatile bool _stop, _enabled;
    private static string? _folder, _currentFile;
    private static string? _fileDay;
    private static int _fileIndex = 1;
    private static long _seq, _run = DateTime.UtcNow.Ticks, _attempt, _dropped, _writeFailures, _diskDropped;
    private static long _rotationBytes = 10 * 1024 * 1024, _retentionBytes = 100 * 1024 * 1024;
    private static int _retentionDays = 14, _capacity = 5000;
    internal static Action? BeforeDrainForTest;
    public static string? Folder => _folder;
    public static string? CurrentFile => _currentFile;
    public static bool Enabled => _enabled;
    public static long WriteFailures => Interlocked.Read(ref _writeFailures);
    public static long DiskDropped => Interlocked.Read(ref _diskDropped);
    public sealed class TraceSubscription : IDisposable
    {
        private readonly object _gate = new();
        private readonly Queue<string> _items = new();
        private bool _disposed;
        private long _dropped;
        public long Dropped { get { lock (_gate) return _dropped; } }
        internal void Enqueue(string line) { lock (_gate) { if (_disposed) return; if (_items.Count == 5000) { _items.Dequeue(); _dropped++; } _items.Enqueue(line); } }
        public string[] Take() { lock (_gate) { var result = _items.ToArray(); _items.Clear(); return result; } }
        public void Dispose() { lock (Sync) Subscribers.Remove(this); lock (_gate) { _disposed = true; _items.Clear(); } }
    }
    public static TraceSubscription Subscribe() { var subscription = new TraceSubscription(); lock (Sync) Subscribers.Add(subscription); return subscription; }
    internal static long CurrentRunId => Ambient.Value?.Id ?? 0;
    internal static long CurrentAttemptId => Ambient.Value?.Attempt ?? 0;
    internal static string CurrentStage => Ambient.Value?.Stage ?? "admission";
    public static long NewRunId() => Interlocked.Increment(ref _run);
    public static IDisposable RunScope(long runId) { var old = Ambient.Value; Ambient.Value = new(runId, old?.Attempt ?? 0); return new Scope(old); }
    internal static IDisposable EnsureAttempt() { var old = Ambient.Value; if (old?.Attempt > 0) return new Scope(old); Ambient.Value = new(old?.Id ?? 0, Interlocked.Increment(ref _attempt)); return new Scope(old); }
    internal static IDisposable EnsureRun() => CurrentRunId == 0 ? RunScope(NewRunId()) : new Scope(Ambient.Value);
    internal static object? CaptureContext() => Ambient.Value;
    internal static IDisposable ResumeContext(object? context, long runId) {
        var previous = Ambient.Value; Ambient.Value = context as Context ?? new Context(runId); return new Scope(previous);
    }
    internal static void Stage(string stage) { if (Ambient.Value is { } context) context.Stage = stage; }

    public static void Configure(string folder)
    {
        lock (Lifecycle) {
            Shutdown();
            try {
                var full = Path.GetFullPath(folder); Directory.CreateDirectory(full);
                Cleanup(full);
                _folder = full; _currentFile = null; _fileDay = null; _fileIndex = 1; _stop = false;
                lock (Sync) { Pending.Clear(); Recent.Clear(); _dropped = 0; _enabled = true; }
                Write("app", "app.start", TraceLevel.Info, "Log session started.", new {
                    version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(),
                    buildTime = File.GetLastWriteTimeUtc(Assembly.GetExecutingAssembly().Location).ToString("O"),
                    exe = Environment.ProcessPath, mode = Program.Mode.ToString(), settings = AyarlarYoneticisi.DosyaYolu,
                    os = RuntimeInformation.OSDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                    runtime = RuntimeInformation.FrameworkDescription,
                    screenCount = (StartupScreens as Array)?.Length, screens = StartupScreens, administrator = IsAdministrator()
                });
                Flush(); // Configuration may touch disk; app.start must precede even a saturated producer queue.
                _writer = new Thread(WriterLoop) { IsBackground = true, Name = "MacroTrace JSONL" }; _writer.Start();
            }
            catch { _enabled = false; _folder = null; _currentFile = null; }
        }
    }
    // Populated only by GUI startup; headless tests never query a desktop.
    internal static object? StartupScreens { get; set; }
    internal static object? ScreenDpi(string device)
    {
        try {
            object? dpi = null;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) => {
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
                if (GetMonitorInfo(monitor, ref info) && info.Device.Equals(device, StringComparison.OrdinalIgnoreCase)
                    && Win32SharedNative.GetDpiForMonitor(monitor, 0, out uint x, out uint y) == 0) {
                    dpi = new { x, y, source = "monitor-effective" }; return false;
                }
                return true;
            }, IntPtr.Zero);
            if (dpi != null) return dpi;
            var dc = CreateDC("DISPLAY", device, null, IntPtr.Zero); if (dc == IntPtr.Zero) return null;
            try { return new { x = GetDeviceCaps(dc, 88), y = GetDeviceCaps(dc, 90), source = "display-dc-fallback" }; } finally { DeleteDC(dc); }
        } catch { return null; }
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfo {
        public int Size; public NativeRect Monitor, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr rectangle, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDC(string driver, string device, string? output, IntPtr init);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    internal static object? WindowState(IntPtr window)
    {
        if (!Enabled) return null;
        try {
            bool exists = Win32SharedNative.IsWindow(window); Win32SharedNative.GetWindowThreadProcessId(window, out uint pid);
            bool? alive = null; try { using var process = Process.GetProcessById((int)pid); alive = !process.HasExited; } catch { alive = false; }
            var title = new StringBuilder(161); var name = new StringBuilder(161);
            if (exists) { Win32SharedNative.GetWindowText(window, title, title.Capacity); Win32SharedNative.GetClassName(window, name, name.Capacity); }
            return new { hwnd = $"0x{window.ToInt64():X}", isWindow = exists, visible = Win32SharedNative.IsWindowVisible(window), minimized = Win32SharedNative.IsIconic(window), pid, processAlive = alive,
                title = Short(title.ToString()), className = Short(name.ToString()) };
        } catch { return null; }
    }
    private static readonly Dictionary<string, long> RateTimes = new();
    internal static void Limited(string area, string stage, string message, object? data = null, Exception? error = null)
    {
        if (!Enabled) return;
        try {
            string key = CurrentRunId + ":" + area + ":" + stage;
            lock (Sync) {
                long now = Environment.TickCount64;
                if (RateTimes.TryGetValue(key, out long previous) && now - previous < 1000) return;
                if (RateTimes.Count > 10000) RateTimes.Clear(); RateTimes[key] = now;
            }
            Warn(area, stage, message, data, error);
        } catch { }
    }
    internal static T Failure<T>(T error, string area, string stage) where T : Exception
    {
        try {
            if (error.InnerException?.Data["MacroTrace.Stage"] is string innerStage) stage = innerStage;
            else if (stage is "Execute" or "action-preflight" or "PauseObserving" && CurrentStage is not ("admission" or "preflight")) stage = CurrentStage;
            error.Data["MacroTrace.Stage"] = stage;
            Stage(stage); Limited(area, stage, "Operation rejected at this stage.", error: error);
        } catch { } return error;
    }
    private static bool? IsAdministrator() { try { using var identity = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator); } catch { return null; } }
    internal static void TestLimits(long rotation = 10 * 1024 * 1024, long retention = 100 * 1024 * 1024, int days = 14, int capacity = 5000)
    { _rotationBytes = rotation; _retentionBytes = retention; _retentionDays = days; _capacity = capacity; }

    private static void Cleanup(string folder)
    {
        var files = new DirectoryInfo(folder).GetFiles("gunluk-*.jsonl").OrderBy(f => f.LastWriteTimeUtc).ToList();
        foreach (var file in files.ToArray()) if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-_retentionDays)) {
            try { file.Delete(); files.Remove(file); } catch { }
        }
        long size = files.Sum(f => f.Length);
        foreach (var file in files) {
            if (size <= _retentionBytes) break;
            try { long length = file.Length; file.Delete(); size -= length; } catch { }
        }
    }
    public static void Write(string area, string stage, TraceLevel level, string message, object? data = null, Exception? error = null)
    {
        if (!_enabled) return;
        try {
            lock (Sync) {
                if (!_enabled) return;
                var item = new { t = DateTimeOffset.Now.ToString("O"), seq = 0L, pid = Environment.ProcessId,
                    th = Environment.CurrentManagedThreadId, run = CurrentRunId, attempt = CurrentAttemptId, area, stage, lvl = level.ToString().ToLowerInvariant(),
                    msg = message, data, err = ErrorData(error) };
                if (Pending.Count >= _capacity) { Pending.Dequeue(); _dropped++; Interlocked.Increment(ref _diskDropped); }
                Pending.Enqueue(item);
            }
            Signal.Set();
        } catch { }
    }
    public static void Info(string area, string stage, string message, object? data = null) => Write(area, stage, TraceLevel.Info, message, data);
    public static void Warn(string area, string stage, string message, object? data = null, Exception? error = null) => Write(area, stage, TraceLevel.Warn, message, data, error);
    public static void Error(string area, string stage, string message, object? data = null, Exception? error = null) => Write(area, stage, TraceLevel.Error, message, data, error);
    public static void Crash(string stage, Exception? error)
    { try { Error("crash", stage, "Unhandled exception.", error: error); Flush(); } catch { } }
    private static object? ErrorData(Exception? error, int depth = 0)
    {
        if (error == null || depth > 8) return null;
        // Never call Exception.ToString: Data and transport response bodies are not diagnostic metadata.
        return new { type = error.GetType().FullName, msg = Safe(error.Message), hr = $"0x{error.HResult:X8}",
            stack = error.StackTrace, inner = error is AggregateException aggregate ? aggregate.InnerExceptions.Take(8).Select(e => ErrorData(e, depth + 1)).ToArray()
                : error.InnerException == null ? Array.Empty<object?>() : new[] { ErrorData(error.InnerException, depth + 1) } };
    }
    internal static void Protect(string? secret)
    {
        // Step values are never written themselves (only their length). Free-text scrubbing of a 1–3 character
        // value would erase those letters from every later message, so such values are not scrubbed.
        if (!Enabled || string.IsNullOrEmpty(secret) || secret.Length < 4) return;
        try { lock (Sync) Secrets.Add(secret); } catch { }
    }
    internal static void Protect(AutomationMacroDefinition definition)
    {
        try { Protect(definition.LaunchArguments); foreach (var step in definition.Steps) { ProtectStep(step.Kind, step.Text); Protect(step.After?.Text); } } catch { }
    }
    internal static void ProtectStep(WindowsStepKind kind, string? text)
    {
        if (!Enabled) return;
        try {
            if (kind is WindowsStepKind.SetText or WindowsStepKind.AppendText or WindowsStepKind.ClearText or WindowsStepKind.WaitForText
                or WindowsStepKind.AcceptDialog or WindowsStepKind.DismissDialog or WindowsStepKind.TypeText or WindowsStepKind.ReplaceSelection) Protect(text);
        } catch { }
    }
    internal static object? Definition(WindowsMacroDefinition? definition)
    {
        try {
            if (!Enabled || definition == null) return null;
            Protect(definition.LaunchArguments);
            foreach (var step in definition.Steps) ProtectStep(step.Kind, step.Text);
            return new { id = definition.Id, name = Short(definition.Name), technology = "Windows", count = definition.Steps.Count, windowScope = definition.WindowScope.ToString(), target = Target(definition.Target) };
        } catch { return null; }
    }
    internal static object? Definition(AutomationMacroDefinition? definition)
    {
        try {
            if (!Enabled || definition == null) return null; Protect(definition);
            return new { id = definition.Id, name = Short(definition.Name), technology = definition.Target?.Technology.ToString(), count = definition.Steps.Count, windowScope = definition.WindowScope.ToString(), target = Target(definition.Target) };
        } catch { return null; }
    }
    // Used on ALL string leaves, including exception messages, status text and metadata.
    internal static string Safe(string? value)
    {
        if (value == null) return "";
        try {
            // Clean URL credentials/query BEFORE secret replacement can split a URL with a redaction marker.
            value = CleanUrls(value);
            lock (Sync) foreach (var secret in Secrets.OrderByDescending(s => s.Length)) value = value.Replace(secret, "[redacted]", StringComparison.Ordinal);
            int body = value.IndexOf("DOM komutu hata verdi:", StringComparison.Ordinal);
            if (body >= 0) value = value[..body] + "DOM command failed: [body redacted]";
            body = value.IndexOf("DOM command failed:", StringComparison.Ordinal);
            if (body >= 0) value = value[..body] + "DOM command failed: [body redacted]";
            body = value.IndexOf("CDP komutu reddedildi:", StringComparison.Ordinal);
            if (body >= 0) value = value[..body] + "CDP command rejected: [body redacted]";
            body = value.IndexOf("CDP command rejected:", StringComparison.Ordinal);
            if (body >= 0) value = value[..body] + "CDP command rejected: [body redacted]";
            value = Regex.Replace(value, "\\(\\\".*?\\\"\\)", "([dialog text redacted])", RegexOptions.Singleline);
            return value;
        } catch { return "[text redacted]"; }
    }
    private static string CleanUrls(string value) => Regex.Replace(value, @"[a-zA-Z][a-zA-Z0-9+.-]*://[^\s\""<>]+", m => CleanUrl(m.Value));
    internal static string CleanUrl(string value)
    {
        try {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is "data" or "javascript") return "[url redacted]";
            var clean = new UriBuilder(uri) { Query = "", Fragment = "", UserName = "", Password = "" };
            return clean.Uri.GetLeftPart(UriPartial.Path);
        } catch { return "[url redacted]"; }
    }
    internal static string Short(string? text) { var safe = Safe(text); return safe.Length > 160 ? safe[..160] : safe; }
    private static object? Sanitize(JsonElement element, string key = "", int depth = 0)
    {
        if (depth > 16) return "[limit]";
        if (element.ValueKind == JsonValueKind.Object) return element.EnumerateObject().ToDictionary(p => p.Name, p => Sanitize(p.Value, p.Name, depth + 1));
        if (element.ValueKind == JsonValueKind.Array) return element.EnumerateArray().Take(512).Select(e => Sanitize(e, key, depth + 1)).ToArray();
        if (element.ValueKind == JsonValueKind.String) {
            string value = element.GetString()!;
            if (key == "area" && value == "testhook") return value;
            // Own timestamp: a protected step value such as "2026-11-29" must not erase the record date.
            if (depth == 1 && key == "t") return value;
            if (key.ToLowerInvariant() is "text" or "value" or "clipboard" or "password" or "body" or "cookies" or "expression" or "result") return new { len = value.Length };
            string safe = Safe(value);
            if (key.ToLowerInvariant() is "title" or "name" or "automationid" or "classname" or "scopename") return safe.Length <= 160 ? safe : safe[..160];
            return safe.Length <= 12000 ? safe : safe[..12000];
        }
        return element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : element.Clone();
    }
    private static void WriterLoop()
    {
        while (!_stop) { Signal.WaitOne(250); try { BeforeDrainForTest?.Invoke(); Drain(); } catch { } }
        Drain();
    }
    private static void Drain()
    {
        lock (DrainGate) DrainCore();
    }
    private static void DrainCore()
    {
        List<string>? notifications = null;
        lock (Sync) { if (Subscribers.Count != 0) notifications = new(); }
        string? firstFailure = null;
        lock (Io) {
            FileStream? activeStream = null;
            string? activePath = null;
            long activeSize = 0;
            try {
                while (true) {
                    object? item;
                    lock (Sync) {
                        if (_dropped > 0) {
                            item = new { t = DateTimeOffset.Now.ToString("O"), seq = 0L, pid = Environment.ProcessId, th = Environment.CurrentManagedThreadId,
                                run = 0, area = "app", stage = "dropped", lvl = "warn", msg = "Old log records dropped at queue limit.", data = new { count = _dropped } };
                            _dropped = 0;
                        } else item = Pending.Count == 0 ? null : Pending.Dequeue();
                    }
                    if (item == null) break;
                    try {
                        var record = (Dictionary<string, object?>)Sanitize(JsonSerializer.SerializeToElement(item))!;
                        record["seq"] = Interlocked.Increment(ref _seq);
                        string line = JsonSerializer.Serialize(record, Json);
                        notifications?.Add(line);
                        Append(line, ref activeStream, ref activePath, ref activeSize);
                        lock (Sync) { Recent.Enqueue(line); while (Recent.Count > 20000) Recent.Dequeue(); }
                    } catch (Exception ex) { if (Interlocked.Increment(ref _writeFailures) == 1) firstFailure = ex.GetType().Name; }
                }
            } finally {
                if (activeStream != null) {
                    try { activeStream.Flush(); } catch { }
                    try { activeStream.Dispose(); } catch { }
                }
            }
        }
        if (notifications != null) {
            TraceSubscription[] subscribers; lock (Sync) subscribers = Subscribers.ToArray();
            foreach (var line in notifications) foreach (var subscriber in subscribers) { try { subscriber.Enqueue(line); } catch { } }
        }
        if (firstFailure != null) Warn("app", "trace.write-failed", "Failed to write log record.", new { errorType = firstFailure });
    }
    private static void Append(string line, ref FileStream? activeStream, ref string? activePath, ref long activeSize)
    {
        if (_folder == null) return;
        string stem = "gunluk-" + DateTime.Now.ToString("yyyyMMdd");
        if (_fileDay != stem) {
            if (activeStream != null) {
                try { activeStream.Flush(); } catch { }
                try { activeStream.Dispose(); } catch { }
                activeStream = null; activePath = null; activeSize = 0;
            }
            _fileDay = stem; _fileIndex = 1;
            foreach (string file in Directory.GetFiles(_folder, stem + "*.jsonl")) {
                var match = Regex.Match(Path.GetFileName(file), "^" + stem + @"(?:-(\d+))?\.jsonl$");
                if (match.Success && (!match.Groups[1].Success || int.TryParse(match.Groups[1].Value, out _)))
                    _fileIndex = Math.Max(_fileIndex, match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 1);
            }
        }
        byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
        if (activeStream != null && activePath != null && (activeSize == 0 || activeSize + bytes.Length <= _rotationBytes)) {
            activeStream.Write(bytes);
            activeSize += bytes.Length;
            _currentFile = activePath;
            return;
        }
        if (activeStream != null) {
            try { activeStream.Flush(); } catch { }
            try { activeStream.Dispose(); } catch { }
            activeStream = null; activePath = null; activeSize = 0;
        }
        for (int index = _fileIndex; index <= 10000; index++) {
            string path = Path.Combine(_folder, stem + (index == 1 ? "" : "-" + index) + ".jsonl");
            long size = File.Exists(path) ? new FileInfo(path).Length : 0;
            if (size > 0 && size + bytes.Length > _rotationBytes) continue;
            var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            // Preserve a crash-truncated shard; start a new one instead of joining two JSON records.
            if (stream.Length > 0) {
                stream.Seek(-1, SeekOrigin.End);
                if (stream.ReadByte() != '\n') { stream.Dispose(); continue; }
            }
            stream.Seek(0, SeekOrigin.End);
            stream.Write(bytes);
            activeStream = stream;
            activePath = path;
            activeSize = stream.Position;
            _currentFile = path;
            _fileIndex = index;
            return;
        }
    }
    public static void Flush() { try { Drain(); } catch { } }
    internal static void Shutdown()
    {
        try {
            _enabled = false; _stop = true; Signal.Set();
            if (_writer != null && _writer != Thread.CurrentThread) _writer.Join();
            _writer = null; Flush();
            TraceSubscription[] subscriptions; lock (Sync) subscriptions = Subscribers.ToArray();
            foreach (var subscription in subscriptions) subscription.Dispose();
        } catch { }
    }
    internal static string[] RecentLines() { Flush(); lock (Sync) return Recent.ToArray(); }
    public static string Summarize(long? runId = null)
    {
        try {
            Flush(); string[] lines; lock (Sync) lines = Recent.ToArray();
            var recent = Parse(lines);
            long desired = runId ?? Run(recent.LastOrDefault(e => Field(e, "area") is "run" or "step"));
            if (!recent.Any(e => Run(e) == desired && Field(e, "stage") == "run.begin") && _folder != null)
                lines = new DirectoryInfo(_folder).GetFiles("gunluk-*.jsonl").OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal)
                    .SelectMany(f => File.ReadLines(f.FullName, Encoding.UTF8)).ToArray();
            return SummarizeLines(lines, runId);
        }
        catch { return "Could not read macro log."; }
    }
    private static List<JsonElement> Parse(IEnumerable<string> lines)
    {
        var records = new List<JsonElement>();
        foreach (var line in lines) { try { using var doc = JsonDocument.Parse(line); records.Add(doc.RootElement.Clone()); } catch { } }
        return records;
    }
    private static string Field(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) ? value.ToString() : "";
    private static long Run(JsonElement item) => long.TryParse(Field(item, "run"), out var run) ? run : 0;
    private static string SummarizeLines(IEnumerable<string> lines, long? runId)
    {
        var records = Parse(lines);
        long id = runId ?? records.LastOrDefault(e => Field(e, "stage") is "run.begin" or "run.end").LetRun();
        if (id == 0) return "No macro runs yet.";
        var run = records.Where(e => Run(e) == id).ToArray();
        if (run.Length == 0) return $"Run not found: {id}";
        static JsonElement Data(JsonElement item) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("data", out var d) ? d : default;
        var begin = Data(run.FirstOrDefault(e => Field(e, "stage") == "run.begin"));
        var output = new StringBuilder($"Macro run: {id}\nMacro: {Field(begin, "name")} • type: {Field(begin, "technology")} • id: {Field(begin, "id")}\nTarget: {Field(begin, "target")}\n");
        if (!run.Any(e => Field(e, "stage") == "run.begin")) output.AppendLine("Missing start record; this run in the log may be incomplete.");
        foreach (var item in run) {
            string stage = Field(item, "stage"); var data = Data(item);
            if (stage == "step.begin") output.AppendLine($"Step {Field(data, "number")}/{Field(data, "total")}: {Field(data, "kind")} • timeout: {Field(data, "timeoutMs")} ms");
            if (stage == "step.end") output.AppendLine($"Step {Field(data, "number")} result: {Field(data, "status")} • {Field(data, "elapsedMs")} ms • sent: {Field(data, "Sent")} • {Field(item, "msg")}");
            if (stage == "step.fail") output.AppendLine($"Aborted step: {Field(data, "number")}\nStage: {Field(data, "stage")}\nReason: {Field(item, "msg")}");
            if (stage == "run.end") output.AppendLine($"Run result: {Field(data, "status")} • elapsed: {Field(data, "elapsedMs")} ms • {Field(item, "msg")}");
            if (Field(item, "lvl") is "error" or "warn" && stage != "step.fail") output.AppendLine($"Diag ({Field(item, "area")}/{stage}): {Field(item, "msg")} {data}");
            if (item.TryGetProperty("err", out var error)) AppendError(error, output);
        }
        if (!run.Any(e => Field(e, "stage") == "run.end")) output.AppendLine("Missing end record; process may have been interrupted or records dropped.");
        return output.ToString();
    }
    private static void AppendError(JsonElement error, StringBuilder output)
    {
        if (error.ValueKind != JsonValueKind.Object) return;
        output.AppendLine($"Exception: {Field(error, "type")} ({Field(error, "hr")}): {Field(error, "msg")}");
        if (error.TryGetProperty("inner", out var inner) && inner.ValueKind == JsonValueKind.Array) foreach (var item in inner.EnumerateArray()) AppendError(item, output);
    }
    private static long LetRun(this JsonElement item) => Run(item);
    internal static int Report(string path, int count = 5)
    {
        try {
            // Streaming input, malformed/truncated final lines do not hide previous valid records.
            var lines = File.ReadLines(path, Encoding.UTF8).ToArray(); var records = Parse(lines);
            foreach (long id in records.Where(e => Field(e, "area") is "run" or "step").Select(Run).Where(id => id != 0)
                .Reverse().Distinct().Take(Math.Clamp(count, 1, 100)).Reverse())
                Console.WriteLine(SummarizeLines(lines, id));
            Console.WriteLine("Last 20 crash/error records:");
            foreach (var error in records.Where(e => Field(e, "area") == "crash" || Field(e, "lvl") == "error").TakeLast(20)) Console.WriteLine(error.GetRawText());
        } catch (Exception ex) { Console.WriteLine("Could not read log report: " + Safe(ex.Message)); }
        return 0;
    }
    private static object? SafeData(Func<object?> read) { if (!Enabled) return null; try { return read(); } catch { return null; } }
    internal static object? Target(AutomationTarget? target) => SafeData(() => target?.Technology == AutomationTechnology.Windows ? Target(target.Windows)
        : target?.Electron is { } e ? new { exe = e.Process.ExecutablePath, pid = e.Process.ProcessId, url = CleanUrl(e.Page.Url), technology = "Electron" } : new { technology = "System" });
    internal static object? Target(WindowsWindowTarget? target) => SafeData(() => target == null ? null : new { exe = target.ExecutablePath, pid = target.ProcessId,
        hwnd = $"0x{target.Handle:X}", className = Short(target.ClassName), title = Short(target.Title), frameworkId = Short(target.FrameworkId) });
    internal static object? Selector(AutomationSelector? selector) => SafeData(() => selector?.Windows is { } windows ? Selector(windows)
        : selector?.Electron is { } electron ? new { css = Short(electron.Css), role = Short(electron.Role), name = Short(electron.Name), url = CleanUrl(electron.Origin) } : null);
    internal static object? Selector(WindowsElementSelector selector) => SafeData(() => new { controlType = selector.ControlType, name = Short(selector.Name), nameMatch = selector.NameMatch.ToString(), namePattern = Short(selector.NamePattern),
        automationId = Short(selector.AutomationId), className = Short(selector.ClassName), frameworkId = Short(selector.FrameworkId),
        runtimeId = Short(selector.RuntimeId), selector.Web, depth = selector.Ancestors.Count, selector.ScopeIsMain, contentScope = selector.ContentScope.ToString(),
        scopeName = Short(selector.ScopeName), scopeClassName = Short(selector.ScopeClassName),
        url = selector.WebHost == null ? null : CleanUrl(selector.WebHost), webDocument = selector.WebDocument, ancestors = selector.Ancestors.Select(PartSummary).ToArray(),
        selectedTabs = selector.SelectedTabs.Select(PartSummary).ToArray(), selectedTabRuntimeIds = selector.SelectedTabRuntimeIds.Select(Short).ToArray(),
        webAnchors = selector.WebAnchors?.Select(PartSummary).ToArray() });
    private static object PartSummary(WindowsSelectorPart part) => new { part.ControlType, automationId = Short(part.AutomationId), name = Short(part.Name), className = Short(part.ClassName) };
    // Presentation telemetry is independent of disk logging and cannot affect execution.
    internal static event Action<long, int, int>? StepObserved;
    internal static void BeginStep(int number, int total, AutomationStep step) {
        if (StepObserved is { } observers) foreach (Action<long, int, int> observer in observers.GetInvocationList()) {
            try { observer(CurrentRunId, number, total); } catch { }
        }
        if (!Enabled) return;
        try {
        Stage("preflight"); ProtectStep(step.Kind, step.Text); Protect(step.After?.Text);
        Info("step", "step.begin", "Step started.", new { number, total, kind = step.Kind.ToString(), selector = Selector(step.Element), timeoutMs = step.TimeoutMs, text = new { len = step.Text.Length } });
        } catch { }
    }
}
