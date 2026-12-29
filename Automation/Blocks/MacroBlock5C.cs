using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CustomTouchpad;

// blok-5 C: pencere durumu, pencere kapatma, çalışma alanı (yerleşim sakla / hazırla).
// Gerçek pencere işleri IWorkspace arkasındadır; testler yalnız sahtesini kullanır. Yerleşim verisi layout.save adımının
// kendi argümanında (entries) durur, yani makronun kendi JSON'una yazılır; ayrı dosya ve yeni model alanı yoktur.
internal sealed record WorkWindow(long Handle, int ProcessId, string ExePath, string Title, string? Aumid = null);
internal sealed record WorkMonitor(string Name, Rectangle Work, bool Primary);
internal interface IWorkspace
{
    int OwnProcessId { get; }
    int ProcessOf(long handle);
    bool Exists(long handle);
    bool IsMinimized(long handle);
    bool IsMaximized(long handle);
    bool IsTopmost(long handle);
    void Minimize(long handle);
    void Maximize(long handle);
    void Restore(long handle);
    void SetTopmost(long handle, bool topmost);
    // Kapatma isteği gönderildi mi (UIA WindowPattern.Close; yoksa WM_CLOSE). Zorla sonlandırma yoktur.
    bool RequestClose(long handle);
    IReadOnlyList<WorkWindow> VisibleWindows();
    IReadOnlyList<WorkMonitor> Monitors();
    WorkMonitor MonitorOf(long handle);
    Task Delay(TimeSpan span, CancellationToken token);
}
internal interface IMacroWorkspaceHost { IWorkspace Workspace { get; } }

// Kayıtlı yerleşim satırı: exe yolu, başlıkta geçen metin (boş olabilir), monitör adı, çalışma alanına göre oransal dikdörtgen, durum, opsiyonel UWP AUMID.
internal sealed record LayoutEntry(string exe, string title, string monitor, double x, double y, double w, double h, string state, string? aumid = null);

internal static class MacroBlock5C
{
    internal static readonly string[] WindowStates = { "küçült", "büyüt", "normal", "üstte tut", "üstte tutmayı bırak" };
    internal static readonly string[] YesNo = { "hayır", "evet" };
    internal const int MaxEntries = 16;
    internal static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(3), LaunchWait = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private static SystemCommandParam P(string id, string label, string kind = "text", bool required = false, string[]? choices = null) => new(id, label, kind, required, choices);
    private static SystemCommandInfo C(string id, string cat, string title, string description, params SystemCommandParam[] p) => new(id, cat, title, description, p);
    internal static readonly SystemCommandInfo[] Commands = {
        C("window.state", "Windows", "Change window state", "Minimizes, maximizes, restores, or pins the selected window on top.", P("window", "Window", "window", true), P("state", "State", "choice", true, WindowStates)),
        C("window.close", "Windows", "Close window", "Sends a normal close request to the selected window.", P("window", "Window", "window", true)),
        C("window.returnPrevious", "Windows", "Return to previous window", "Brings back the window that was focused before the macro started."),
        C("layout.save", "Windows", "Save window layout", "Saves open window positions and sizes inside this macro under 'Name'.", P("name", "Name", "text", true), P("entries", "Windows", "layout", true)),
        C("layout.apply", "Windows", "Apply window layout", "Applies a layout saved in this macro and optionally launches missing apps.", P("name", "Layout name", "layoutName", true), P("launchMissing", "Launch missing apps", "choice", false, YesNo))
    };
    internal static bool Handles(string id) => Commands.Any(c => c.Id == id);

    // ---- yerleşim verisi ----
    internal static string EntriesJson(IEnumerable<LayoutEntry> entries) => JsonSerializer.Serialize(entries.ToArray(), Compact);
    internal static LayoutEntry[] ParseEntries(string json) {
        try { return JsonSerializer.Deserialize<LayoutEntry[]>(json) ?? throw new InvalidDataException("Layout is empty."); }
        catch (JsonException) { throw new InvalidDataException("Could not read layout data; save the layout again."); }
    }
    internal static string? EntriesError(string json) {
        LayoutEntry[] entries;
        try { entries = ParseEntries(json); } catch (InvalidDataException ex) { return ex.Message; }
        if (entries.Length == 0) return "Layout must include at least one window.";
        if (entries.Length > MaxEntries) return $"Layout can include at most {MaxEntries} windows.";
        foreach (var e in entries) {
            if (e == null || string.IsNullOrWhiteSpace(e.exe) || !Path.IsPathFullyQualified(e.exe) || !Path.GetExtension(e.exe).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return "Yerleşimdeki uygulama yolu geçersiz.";
            if ((e.title ?? "").Length > 200 || (e.monitor ?? "").Length > 64) return "Invalid layout entry.";
            if (e.aumid != null && (e.aumid.Length > 256 || e.aumid.Contains('\0'))) return "Invalid layout entry.";
            if (e.state is not ("normal" or "büyük")) return "Invalid layout window state.";
            if (!double.IsFinite(e.x) || !double.IsFinite(e.y) || !double.IsFinite(e.w) || !double.IsFinite(e.h) || e.w <= 0 || e.h <= 0 || e.w > 1.5 || e.h > 1.5 || e.x < -1 || e.y < -1 || e.x > 1.5 || e.y > 1.5) return "Yerleşim konumu geçersiz.";
        }
        return null;
    }
    internal static int EntryCount(SystemCommandCall call) { try { return ParseEntries(call.Args.GetValueOrDefault("entries", "")).Length; } catch (InvalidDataException) { return 0; } }

    internal static string? Validation(SystemCommandCall call) {
        string A(string key) => call.Args.GetValueOrDefault(key, "");
        switch (call.Id) {
            case "layout.save":
                if (A("name").Trim().Length == 0 || A("name").Length > 64) return "Layout name must be 1–64 characters.";
                return EntriesError(A("entries"));
            case "layout.apply":
                if (A("name").Trim().Length == 0 || A("name").Length > 64) return "Layout name must be 1–64 characters.";
                return null;
        }
        return null;
    }

    // ---- yakalama (düzenleme anında, kayıt penceresi) ----
    internal static LayoutEntry Capture(IWorkspace ws, IWindowPlacement place, WorkWindow window, bool includeTitle) {
        if (window.ProcessId == ws.OwnProcessId) throw new InvalidDataException("CustomTouchpad's own window cannot be added to a layout.");
        if (!ws.Exists(window.Handle)) throw new InvalidDataException("Window no longer exists: " + window.Title);
        if (ws.IsMinimized(window.Handle)) throw new InvalidDataException("Minimized windows cannot be saved to a layout: " + window.Title);
        var monitor = ws.MonitorOf(window.Handle);
        bool maximized = ws.IsMaximized(window.Handle);
        double x = 0, y = 0, w = 1, h = 1;
        if (!maximized) {
            var frame = place.GetVisible(window.Handle); var work = monitor.Work;
            if (work.Width <= 0 || work.Height <= 0) throw new InvalidDataException("Could not read monitor work area.");
            x = Math.Round((frame.X - work.X) / (double)work.Width, 4); y = Math.Round((frame.Y - work.Y) / (double)work.Height, 4);
            w = Math.Round(frame.Width / (double)work.Width, 4); h = Math.Round(frame.Height / (double)work.Height, 4);
        }
        return new LayoutEntry(window.ExePath, includeTitle ? window.Title : "", monitor.Name, x, y, w, h, maximized ? "büyük" : "normal", window.Aumid);
    }
    // Aynı uygulamanın birden çok görünür penceresi varsa ayırt etmek için başlık da saklanır.
    internal static LayoutEntry[] CaptureAll(IWorkspace ws, IWindowPlacement place, IEnumerable<WorkWindow> chosen) {
        var all = ws.VisibleWindows(); var list = new List<LayoutEntry>();
        foreach (var window in chosen) list.Add(Capture(ws, place, window, all.Count(o => SameApp(o, window.ExePath, window.Aumid)) > 1));
        if (list.Count == 0) throw new InvalidDataException("Select at least one window for the layout.");
        if (list.Count > MaxEntries) throw new InvalidDataException($"Layout can include at most {MaxEntries} windows.");
        return list.ToArray();
    }

    // ---- window.state ----
    internal static async Task<AutomationActionResult> SetState(IWorkspace ws, long handle, string state, CancellationToken token) {
        if (ws.ProcessOf(handle) == ws.OwnProcessId) throw new InvalidDataException("CustomTouchpad's own window cannot be modified.");
        if (!ws.Exists(handle)) throw new WindowsOperationException("Window no longer exists; state was not changed.");
        Func<bool> ok = state switch {
            "küçült" => () => ws.IsMinimized(handle), "büyüt" => () => ws.IsMaximized(handle) && !ws.IsMinimized(handle),
            "normal" => () => !ws.IsMinimized(handle) && !ws.IsMaximized(handle), "üstte tut" => () => ws.IsTopmost(handle),
            "üstte tutmayı bırak" => () => !ws.IsTopmost(handle), _ => throw new InvalidDataException("Invalid window state.") };
        bool changed = false;
        try {
            changed = true;
            switch (state) {
                case "küçült": ws.Minimize(handle); break;
                case "büyüt": ws.Maximize(handle); break;
                case "normal": ws.Restore(handle); break;
                case "üstte tut": ws.SetTopmost(handle, true); break;
                default: ws.SetTopmost(handle, false); break;
            }
            // Geri okuma: durum değişimi eşzamansız olabilir; en çok ~1 sn beklenir.
            for (int i = 0; i < 10; i++) {
                token.ThrowIfCancellationRequested();
                if (ok()) return new(AutomationStatus.Verified, "Window state updated: " + state, true);
                await ws.Delay(TimeSpan.FromMilliseconds(100), token).ConfigureAwait(false);
            }
            return ok() ? new(AutomationStatus.Verified, "Window state updated: " + state, true) : new(AutomationStatus.Uncertain, "Window state could not be verified on readback: " + state, true);
        } catch (Exception ex) when (changed && ex is not OperationCanceledException and not WindowsOperationException) {
            throw new WindowsOperationException("Window state result is uncertain; not retried.", true, ex);
        }
    }

    // ---- window.close ----
    internal static async Task<AutomationActionResult> Close(IWorkspace ws, long handle, CancellationToken token) {
        if (ws.ProcessOf(handle) == ws.OwnProcessId) throw new InvalidDataException("CustomTouchpad's own window cannot be closed.");
        if (!ws.Exists(handle)) return new(AutomationStatus.Verified, "Window is already closed", false);
        bool sent;
        try { sent = ws.RequestClose(handle); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new WindowsOperationException("Could not send close request: " + ex.Message, false, ex); }
        if (!sent) throw new WindowsOperationException("Could not send close request.");
        var waited = TimeSpan.Zero;
        while (waited < CloseWait) {
            token.ThrowIfCancellationRequested();
            if (!ws.Exists(handle)) return new(AutomationStatus.Verified, "Window closed", true);
            var step = TimeSpan.FromMilliseconds(100);
            await ws.Delay(step, token).ConfigureAwait(false); waited += step;
        }
        // Kaydetme sorusu çıkmış olabilir; makro ona dokunmaz, başarısızlık da değildir.
        return ws.Exists(handle) ? new(AutomationStatus.Uncertain, "Window did not close (a save prompt may be open)", true) : new(AutomationStatus.Verified, "Window closed", true);
    }

    // ---- layout.apply ----
    internal static Func<string, string?> ResolveUwpAumidByTitle { get; set; } = DefaultResolveUwpAumidByTitle;
    private static string? DefaultResolveUwpAumidByTitle(string title) {
        if (string.IsNullOrWhiteSpace(title)) return null;
        string? Query() {
            try {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return null;
                dynamic? shell = Activator.CreateInstance(shellType);
                if (shell == null) return null;
                dynamic? folder = shell.NameSpace("shell:AppsFolder");
                if (folder == null) return null;
                dynamic items = folder.Items();
                int count = (int)items.Count;
                string? partial = null;
                var tr = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
                for (int i = 0; i < count; i++) {
                    dynamic? item = items.Item(i);
                    if (item == null) continue;
                    string? name = item.Name as string;
                    string? path = item.Path as string;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path) || !WindowsPackageIdentity.Valid(path)) continue;
                    if (name.Equals(title, StringComparison.CurrentCultureIgnoreCase) || tr.Compare(name, title, CompareOptions.IgnoreCase) == 0)
                        return path;
                    if (partial == null && (name.Contains(title, StringComparison.CurrentCultureIgnoreCase) || tr.IndexOf(name, title, CompareOptions.IgnoreCase) >= 0))
                        partial = path;
                }
                return partial;
            } catch (Exception ex) when (ex is not OperationCanceledException) {
                MacroTrace.Warn("window", "layout.resolve-aumid", "Could not resolve UWP AUMID from AppsFolder.", new { title }, ex);
                return null;
            }
        }
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return Query();
        string? resolved = null;
        var sta = new Thread(() => resolved = Query()) { IsBackground = true, Name = "AppsFolder AUMID Lookup" };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join(TimeSpan.FromSeconds(5));
        return resolved;
    }
    private static bool SameExe(WorkWindow w, string exe) => w.ExePath.Equals(exe, StringComparison.OrdinalIgnoreCase);
    private static bool SameApp(WorkWindow w, string exe, string? aumid)
        => !string.IsNullOrWhiteSpace(aumid)
            ? (!string.IsNullOrWhiteSpace(w.Aumid) ? string.Equals(w.Aumid, aumid, StringComparison.OrdinalIgnoreCase) : SameExe(w, exe))
            : SameExe(w, exe);
    internal static async Task<AutomationActionResult> Apply(IWorkspace ws, IWindowPlacement place, IMacroLocalHost host, LayoutEntry[] entries, bool launchMissing, CancellationToken token) {
        int placed = 0, skipped = 0, launched = 0, ambiguous = 0, unverified = 0, primaryFallback = 0; bool touched = false;
        var used = new HashSet<long>();
        var monitors = ws.Monitors();
        var primary = monitors.FirstOrDefault(m => m.Primary) ?? monitors.FirstOrDefault();
        foreach (var entry in entries) {
            token.ThrowIfCancellationRequested();
            bool isFrameHost = Path.GetFileName(entry.exe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
            string? effectiveAumid = !string.IsNullOrWhiteSpace(entry.aumid)
                ? entry.aumid
                : (isFrameHost && !string.IsNullOrWhiteSpace(entry.title) ? ResolveUwpAumidByTitle(entry.title) : null);
            List<WorkWindow> Candidates() => ws.VisibleWindows().Where(w => w.ProcessId != ws.OwnProcessId && !used.Contains(w.Handle) && SameApp(w, entry.exe, effectiveAumid)
                && (string.IsNullOrEmpty(entry.title) || w.Title.Contains(entry.title, StringComparison.CurrentCultureIgnoreCase))).ToList();
            var found = Candidates(); long? handle = null; bool wasLaunched = false;
            if (found.Count == 1) handle = found[0].Handle;
            else if (found.Count > 1) { ambiguous++; skipped++; continue; }
            else if (launchMissing) {
                var before = ws.VisibleWindows().Select(w => w.Handle).ToHashSet();
                try {
                    touched = true;
                    if (!string.IsNullOrWhiteSpace(effectiveAumid))
                        host.Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "shell:AppsFolder\\" + effectiveAumid);
                    else
                        host.Open(entry.exe, "");
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { skipped++; continue; }
                var waited = TimeSpan.Zero; List<WorkWindow> fresh = new();
                while (waited < LaunchWait) {
                    token.ThrowIfCancellationRequested();
                    fresh = Candidates().Where(w => !before.Contains(w.Handle)).ToList();
                    if (fresh.Count >= 1) { await ws.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false); fresh = Candidates().Where(w => !before.Contains(w.Handle)).ToList(); break; } // ikinci pencere hemen ardından belirebilir
                    var step = TimeSpan.FromMilliseconds(250); await ws.Delay(step, token).ConfigureAwait(false); waited += step;
                }
                if (fresh.Count == 1) { handle = fresh[0].Handle; wasLaunched = true; }
                else { if (fresh.Count > 1) ambiguous++; skipped++; continue; }
            }
            else { skipped++; continue; }
            used.Add(handle!.Value);
            var monitor = monitors.FirstOrDefault(m => m.Name == entry.monitor);
            if (monitor == null) { monitor = primary; primaryFallback++; }
            if (monitor == null) { skipped++; continue; }
            var work = monitor.Work;
            var rect = entry.state == "büyük" ? work : new Rectangle(work.X + (int)Math.Round(entry.x * work.Width), work.Y + (int)Math.Round(entry.y * work.Height), (int)Math.Round(entry.w * work.Width), (int)Math.Round(entry.h * work.Height));
            try {
                touched = true;
                if (place.IsMinimized(handle.Value) || place.IsMaximized(handle.Value)) place.Restore(handle.Value);
                place.SetVisible(handle.Value, rect);
                if (entry.state == "büyük") { ws.Maximize(handle.Value); if (!ws.IsMaximized(handle.Value)) unverified++; }
                else if (!place.Exists(handle.Value) || place.IsMinimized(handle.Value) || place.IsMaximized(handle.Value) || !MacroBlock4B.Near(place.GetVisible(handle.Value), rect)) unverified++;
            } catch (Exception ex) when (ex is not OperationCanceledException) { skipped++; if (wasLaunched) launched++; continue; }
            placed++; if (wasLaunched) launched++;
        }
        string message = $"{placed} window(s) placed, {skipped} skipped, {launched} launched";
        if (ambiguous > 0) message += $" ({ambiguous} ambiguous, skipped)";
        if (primaryFallback > 0) message += $"; {primaryFallback} entry/entries fell back to the primary monitor";
        if (unverified > 0) message += $"; {unverified} window(s) did not accept the placement";
        bool sent = touched || placed > 0 || launched > 0;
        return new(placed > 0 && unverified == 0 ? AutomationStatus.Verified : AutomationStatus.Uncertain, message, sent);
    }

    // ---- çalıştırma ----
    internal static async Task<AutomationActionResult> Execute(AutomationStep step, SystemCommandCall c, MacroValues values, IMacroLocalHost host, MacroWindowContext? context, CancellationToken token) {
        string A(string key, string fallback = "") => c.Args.GetValueOrDefault(key, fallback) is { Length: > 0 } v ? v : fallback;
        token.ThrowIfCancellationRequested();
        switch (c.Id) {
            case "layout.save": {
                var entries = ParseEntries(A("entries"));
                return new(AutomationStatus.Verified, $"Layout saved: {A("name")} ({entries.Length} window(s))", false);
            }
            case "layout.apply": {
                var ws = (host as IMacroWorkspaceHost)?.Workspace ?? throw new InvalidDataException("This environment does not support workspace layouts.");
                var place = (host as IMacroPlacementHost)?.Placement ?? throw new InvalidDataException("This environment does not support window placement.");
                string json = context?.FindLayout?.Invoke(A("name")) ?? throw new InvalidDataException($"No layout named '{A("name")}' exists in this macro; add 'Save window layout' first.");
                if (EntriesError(json) is { } error) throw new InvalidDataException(error);
                return await Apply(ws, place, host, ParseEntries(json), A("launchMissing", "hayır") == "evet", token).ConfigureAwait(false);
            }
            case "window.returnPrevious":
                throw new InvalidDataException("Returning to the previous window is only supported inside the macro runner.");
            case "window.state": case "window.close": {
                if (context == null) throw new InvalidDataException("Window actions require a runtime context.");
                var ws = (host as IMacroWorkspaceHost)?.Workspace ?? throw new InvalidDataException("This environment does not support window actions.");
                var target = await context.ResolveReference(A("window", "ana"), token).ConfigureAwait(false);
                if (target.ProcessId == ws.OwnProcessId) throw new InvalidDataException("CustomTouchpad's own window cannot be modified.");
                return c.Id == "window.close" ? await Close(ws, target.Handle, token).ConfigureAwait(false) : await SetState(ws, target.Handle, A("state"), token).ConfigureAwait(false);
            }
        }
        throw new InvalidDataException("Local command not found.");
    }
}

// Gerçek Win32 uygulaması. Yalnız çalışan N içinde kullanılır; testler dokunmaz.
internal sealed class Win32Workspace : IWorkspace
{
    internal static readonly Win32Workspace Instance = new();
    private delegate bool EnumProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder text, int count);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
    public int OwnProcessId => Environment.ProcessId;
    public int ProcessOf(long handle) { GetWindowThreadProcessId((IntPtr)handle, out uint pid); return (int)pid; }
    public bool Exists(long handle) => IsWindow((IntPtr)handle);
    public bool IsMinimized(long handle) => IsIconic((IntPtr)handle);
    public bool IsMaximized(long handle) => Win32SharedNative.IsZoomed((IntPtr)handle);
    public bool IsTopmost(long handle) => (GetWindowLong((IntPtr)handle, -20) & 0x8) != 0;
    public void Minimize(long handle) => ShowWindow((IntPtr)handle, 6);
    public void Maximize(long handle) => ShowWindow((IntPtr)handle, 3);
    public void Restore(long handle) => ShowWindow((IntPtr)handle, 9);
    public void SetTopmost(long handle, bool topmost) {
        if (!SetWindowPos((IntPtr)handle, (IntPtr)(topmost ? -1 : -2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010)) throw new WindowsOperationException("Could not change always-on-top state.");
    }
    internal static bool RequestCloseCore(Func<Action, bool> runUiaCloseWithInvokeMark, Func<bool> postWmClose, TimeSpan uiaTimeout)
    {
        object gate = new();
        bool timedOut = false;
        bool closeInvoked = false;
        bool closeSucceeded = false;
        var thread = new Thread(() => {
            try {
                bool ok = runUiaCloseWithInvokeMark(() => {
                    lock (gate) {
                        if (timedOut) throw new OperationCanceledException();
                        closeInvoked = true;
                    }
                });
                if (ok) closeSucceeded = true;
            }
            catch (Exception) { }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join(uiaTimeout);
        bool mayHaveSent;
        lock (gate) {
            timedOut = true;
            mayHaveSent = closeInvoked;
        }
        if (closeSucceeded || mayHaveSent) return true;
        return postWmClose();
    }
    public bool RequestClose(long handle) => RequestCloseCore(
        markBeforeInvoke => {
            using var automation = new FlaUI.UIA3.UIA3Automation();
            var window = automation.FromHandle((IntPtr)handle).Patterns.Window.PatternOrDefault;
            if (window == null) return false;
            markBeforeInvoke();
            window.Close();
            return true;
        },
        () => PostMessage((IntPtr)handle, 0x0010, IntPtr.Zero, IntPtr.Zero), // WM_CLOSE
        TimeSpan.FromSeconds(2));
    private static string? ExePath(uint pid) {
        IntPtr process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == IntPtr.Zero) return null;
        try { var text = new StringBuilder(1024); int size = text.Capacity; return QueryFullProcessImageName(process, 0, text, ref size) ? text.ToString() : null; }
        finally { CloseHandle(process); }
    }
    public IReadOnlyList<WorkWindow> VisibleWindows() {
        var list = new List<WorkWindow>(); var paths = new Dictionary<uint, string?>();
        EnumWindows((h, _) => {
            if (list.Count >= 512) return false;
            if (!IsWindowVisible(h) || Win32SharedNative.GetWindow(h, 4) != IntPtr.Zero || (GetWindowLong(h, -20) & 0x80) != 0) return true; // sahipli ve araç pencereleri değil
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            int length = GetWindowTextLength(h); if (length <= 0) return true;
            var text = new StringBuilder(length + 2); GetWindowText(h, text, text.Capacity);
            GetWindowThreadProcessId(h, out uint pid);
            if (!paths.TryGetValue(pid, out var path)) paths[pid] = path = ExePath(pid);
            if (path != null) {
                string? aumid = null;
                if (Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) {
                    try { aumid = WindowsPackageIdentity.WindowAumid(h); } catch { aumid = null; }
                }
                list.Add(new WorkWindow((long)h, (int)pid, path, text.ToString(), aumid));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }
    public IReadOnlyList<WorkMonitor> Monitors() => Screen.AllScreens.Select(s => new WorkMonitor(s.DeviceName, s.WorkingArea, s.Primary)).ToArray();
    public WorkMonitor MonitorOf(long handle) { var s = Screen.FromHandle((IntPtr)handle); return new(s.DeviceName, s.WorkingArea, s.Primary); }
    public Task Delay(TimeSpan span, CancellationToken token) => Task.Delay(span, token);
}
