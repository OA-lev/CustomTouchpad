using System.Text;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CustomTouchpad;

// Device acceptance recorder (--device-trace <folder>). Off unless the flag is given. Writes one JSON object per line:
// raw touchpad frames (coordinates, contact ids, buttons), router decisions, mouse source kinds, device/power/display/
// session events and status messages. No keystrokes, window titles or text content are recorded.
public static class DeviceTrace
{
    private const int MaxLines = 400_000;
    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    private static int _lines;
    private static long _start;
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static bool Enabled { get { lock (Gate) return _writer != null; } }
    public static string? FilePath { get; private set; }
    private static bool _handlersInstalled;

    public static void Start(string folder) => StartCore(folder, true);

    internal static void StartCore(string folder, bool installMouseHook)
    {
        lock (Gate)
        {
        if (_writer != null) throw new InvalidOperationException("Cihaz kaydı zaten çalışıyor.");
        Directory.CreateDirectory(folder);
        string stem = Path.Combine(Path.GetFullPath(folder), $"iz-{DateTime.Now:yyyyMMdd-HHmmss}");
        int suffix = 0;
        FileStream stream;
        while (true) {
            string path = stem + (suffix == 0 ? "" : "-" + suffix) + ".jsonl";
            try { stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); FilePath = path; break; }
            catch (IOException) when (File.Exists(path)) { suffix++; }
        }
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        _lines = 0; _start = Environment.TickCount64;
        WriteLocked("start", new { version = 1, utc = DateTime.UtcNow.ToString("O"), pid = Environment.ProcessId });
        // An exit that bypasses Cleanup must still leave its reason in the trace.
        if (!_handlersInstalled) {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("crash", new { error = e.ExceptionObject?.ToString(), terminating = e.IsTerminating });
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Write("process-exit", new { code = Environment.ExitCode });
        Application.ThreadException += (_, e) => Write("ui-exception", new { error = e.Exception.ToString() });
        _handlersInstalled = true;
        }
        // Passive observer (never blocks): how the OS-level button events relate to the touchpad's own HID button bit.
        if (installMouseHook) { _mouseProc = ObserveMouse; _mouseHook = SetWindowsHookEx(14, _mouseProc, GetModuleHandle(null), 0); }
        WriteLocked("hook", new { installed = _mouseHook != IntPtr.Zero });
        }
    }

    private static HookProc? _mouseProc;
    private static IntPtr _mouseHook;
    private static IntPtr ObserveMouse(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            int m = message.ToInt32();
            if (m is 0x0201 or 0x0202 or 0x0204 or 0x0205 or 0x0207 or 0x0208)
            {
                var info = Marshal.PtrToStructure<MouseLowLevel>(data);
                Write("llmouse", new { msg = m switch { 0x0201 => "LDOWN", 0x0202 => "LUP", 0x0204 => "RDOWN", 0x0205 => "RUP", 0x0207 => "MDOWN", _ => "MUP" },
                    x = info.X, y = info.Y, flags = info.Flags, extra = "0x" + info.ExtraInfo.ToInt64().ToString("X"), t = info.Time });
            }
        }
        return CallNextHookEx(_mouseHook, code, message, data);
    }
    [StructLayout(LayoutKind.Sequential)] private struct MouseLowLevel { public int X, Y; public uint MouseData, Flags, Time; public IntPtr ExtraInfo; }
    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

    public static void Stop()
    {
        lock (Gate)
        {
            if (_writer == null) return;
            if (_mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
            WriteLocked("stop", new { lines = _lines });
            _writer.Dispose(); _writer = null;
        }
    }

    public static void Frame(TouchpadReport frame)
    {
        if (_writer == null) return;
        Write("frame", new {
            dev = frame.Device.ToInt64() & 0xffff, n = frame.ContactCount, complete = frame.IsCompleteFrame,
            l = frame.HasButtonData ? frame.LeftButton : (bool?)null, r = frame.HasButtonData ? frame.RightButton : (bool?)null,
            c = frame.Contacts.Select(c => c == null ? null : new { id = c.ContactId, x = Math.Round(c.Point.X, 1), y = Math.Round(c.Point.Y, 1), t = c.IsTouching, ok = c.IsConfident })
        });
    }

    public static void Event(string kind, object? data = null)
    {
        if (_writer == null) return;
        Write(kind, data);
    }

    private static void Write(string kind, object? data)
    {
        lock (Gate) WriteLocked(kind, data);
    }

    private static void WriteLocked(string kind, object? data)
    {
        if (_writer == null) return;
        if (_lines >= MaxLines)
        {
            if (_lines == MaxLines) { _writer.WriteLine("{\"k\":\"limit\"}"); _lines++; }
            return;
        }
        _lines++;
        _writer.WriteLine(JsonSerializer.Serialize(new { ms = Environment.TickCount64 - _start, k = kind, d = data }, Json));
    }
}
