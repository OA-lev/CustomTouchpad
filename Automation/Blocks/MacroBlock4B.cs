using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CustomTouchpad;

// blok-4 B: pencere yerleştirme, web arama / sayfa bilgisi, görüntü kaydı. Gerçek sistem erişimi arayüzlerin arkasındadır; testler sahte uygular.
internal interface IWindowPlacement
{
    bool Exists(long handle);
    bool IsMinimized(long handle);
    bool IsMaximized(long handle);
    void Restore(long handle);
    // Pencerenin bulunduğu monitörün çalışma alanı (fiziksel piksel; negatif koordinat olabilir).
    Rectangle WorkArea(long handle);
    // Görünen çerçeve (görünmez gölge kenarlar hariç).
    Rectangle GetVisible(long handle);
    void SetVisible(long handle, Rectangle rectangle);
}
internal interface IMacroPlacementHost { IWindowPlacement Placement { get; } }
internal interface IMacroWebHost
{
    void OpenUrl(string url);
    string? WindowTitle(long handle);
    // Adres okunamazsa null; tahmin edilmez.
    string? ReadAddress(long handle, string className, CancellationToken token);
}
internal interface IMacroScreenHost { byte[] CapturePng(long? windowHandle); }

// Çalıştırıcının verdiği pencere bağlamı: geçerli bölüm penceresi ve "ana"/bölüm başvurusu çözücü.
internal sealed record MacroWindowContext(WindowsWindowTarget? Current, Func<string, CancellationToken, Task<WindowsWindowTarget>> ResolveReference, Func<string, string?>? FindLayout = null);

internal static class MacroBlock4B
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static SystemCommandParam P(string id, string label, string kind = "text", bool required = false, string[]? choices = null, int min = 0, int max = 100) => new(id, label, kind, required, choices, min, max);
    private static SystemCommandInfo C(string id, string cat, string title, string description, params SystemCommandParam[] p) => new(id, cat, title, description, p);
    internal static readonly string[] ArrangeModes = { "iki pencere", "sol yarı", "sağ yarı", "tam ekran", "ortada %70" };
    internal static readonly string[] Sites = { "Google", "Google Akademik", "Vikipedi (tr)", "TDK Sözlük", "özel adres" };
    internal const string DefaultShotName = "{{tarih}}_{{saat}}";
    internal static readonly SystemCommandInfo[] Commands = {
        C("window.arrange", "Windows", "Arrange windows", "Snaps one window (or two windows side by side) to the left, right, center, or full screen.", P("mode", "Layout", "choice", false, ArrangeModes), P("window1", "Window 1", "window"), P("window2", "Window 2", "window"), P("ratio", "Window 1 width (%)", "int", false, null, 30, 70)),
        C("web.search", "Web", "Search the web", "Opens your text in the chosen search site or a custom URL (replacing {q}) in the default browser.", P("text", "Search text"), P("site", "Site", "choice", false, Sites), P("customUrl", "Custom URL (must include {q})")),
        C("web.pageInfo", "Web", "Get page title and URL", "Reads the active tab's title and full URL from Edge, Chrome, or Firefox into two variables."),
        C("screenshot.save", "Screen & Vision", "Save screenshot", "Saves a PNG screenshot of the target window or primary display to a folder and stores the file path.", P("target", "Capture target", "choice", false, new[] { "pencere", "tüm ekran" }), P("folder", "Folder", "folder", true), P("name", "File name"))
    };
    internal static bool Handles(string id) => Commands.Any(c => c.Id == id);
    // ---- grup tanımları (en az alanla JSON) ----
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal static string RepeatJson(int count) => JsonSerializer.Serialize(new { kind = "repeat", count }, Compact);
    internal static string ForEachLinesJson(string value) => JsonSerializer.Serialize(new { kind = "forEach", source = "lines", value }, Compact);
    internal static string ForEachFilesJson(string folder, string pattern) => JsonSerializer.Serialize(new { kind = "forEach", source = "files", folder, pattern }, Compact);
    internal static string TimeLimitJson(int seconds) => JsonSerializer.Serialize(new { seconds }, Compact);
    // Döngüde her turda yeniden yapılacak aç-kapa / tek seferlik adımlar (kartta sarı not; reddedilmez).
    internal static bool RepeatsEachRound(WindowsMacroStep step) {
        if (step.Kind is WindowsStepKind.ToggleOn or WindowsStepKind.ToggleOff) return true;
        if (step.Kind != WindowsStepKind.SystemCommand || !SystemCommandCall.TryParse(step.Text, out var call, out _)) return false;
        return call.Id is "audio.toggleSystemMute" or "media.playPause" or "flow.stop" || call.Id == "audio.micMute" && call.Args.GetValueOrDefault("state", "sessiz") == "değiştir" || call.Id.StartsWith("power.", StringComparison.Ordinal) || call.Id.StartsWith("ask.", StringComparison.Ordinal) || call.Id.StartsWith("open.", StringComparison.Ordinal);
    }
    // Çalıştırıcıda pencere bağlamı gerektirenler.
    internal static bool NeedsWindow(string id) => id is "window.arrange" or "web.pageInfo" or "screenshot.save" || (MacroBlock5C.Handles(id) && id != "window.returnPrevious");
    internal static string? OutputPrefix(string id) => id switch { "web.pageInfo" => "başlık", "screenshot.save" => "görüntü", _ => MacroBlock5.OutputPrefix(id) };
    // web.pageInfo ikinci değeri: çıktı adı "başlık…" ise "adres…", değilse "<ad>_adres".
    internal static string AddressName(string title) => title.StartsWith("başlık", StringComparison.Ordinal) ? "adres" + title["başlık".Length..] : title + "_adres";
    internal static bool IsPageInfo(WindowsMacroStep step) => step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _) && call.Id == "web.pageInfo";
    internal static bool IsPageInfo(AutomationStep step) => step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _) && call.Id == "web.pageInfo";

    // ---- doğrulama (taslak ve çalışma) ----
    internal static string? Validation(SystemCommandCall call) {
        string A(string key) => call.Args.GetValueOrDefault(key, "");
        switch (call.Id) {
            case "window.arrange":
                if (A("mode") is { Length: > 0 } mode && !ArrangeModes.Contains(mode)) return "Invalid layout.";
                if (string.IsNullOrEmpty(A("window1"))) return "Select Window 1.";
                if (A("mode") is "" or "iki pencere") {
                    if (string.IsNullOrEmpty(A("window2"))) return "Select Window 2.";
                    if (A("window1") == A("window2")) return "Select two different windows.";
                }
                return null;
            case "web.search":
                if (A("site") == "özel adres" || A("site").Length == 0 && A("customUrl").Length > 0) return CustomUrlError(A("customUrl"));
                return null;
            case "screenshot.save":
                if (MacroValues.References(A("folder")).Any()) return null;
                try { ProtectedFolder(A("folder")); } catch (InvalidDataException ex) { return ex.Message; }
                return null;
        }
        return null;
    }

    // ---- window.arrange ----
    internal static Rectangle[] Layout(Rectangle work, string mode, int percent) {
        int w = work.Width, h = work.Height;
        switch (mode) {
            case "sol yarı": return new[] { new Rectangle(work.X, work.Y, w / 2, h) };
            case "sağ yarı": return new[] { new Rectangle(work.X + w / 2, work.Y, w - w / 2, h) };
            case "tam ekran": return new[] { work };
            case "ortada %70": { int cw = w * 70 / 100, ch = h * 70 / 100; return new[] { new Rectangle(work.X + (w - cw) / 2, work.Y + (h - ch) / 2, cw, ch) }; }
            default: {
                if (percent is < 30 or > 70) throw new InvalidDataException("Ratio must be between 30% and 70%.");
                int left = (int)Math.Round(w * percent / 100.0, MidpointRounding.AwayFromZero);
                return new[] { new Rectangle(work.X, work.Y, left, h), new Rectangle(work.X + left, work.Y, w - left, h) };
            }
        }
    }
    internal const int PlacementTolerance = 8;
    internal static bool Near(Rectangle actual, Rectangle wanted) => Math.Abs(actual.X - wanted.X) <= PlacementTolerance && Math.Abs(actual.Y - wanted.Y) <= PlacementTolerance
        && Math.Abs(actual.Width - wanted.Width) <= PlacementTolerance && Math.Abs(actual.Height - wanted.Height) <= PlacementTolerance;
    internal static AutomationActionResult Arrange(IWindowPlacement placement, IReadOnlyList<long> handles, string mode, int percent, CancellationToken token) {
        int expected = mode is "" or "iki pencere" ? 2 : 1;
        if (handles.Count != expected || handles.Distinct().Count() != handles.Count) throw new InvalidDataException("Layout requires " + (expected == 2 ? "two different windows" : "one window") + ".");
        foreach (long handle in handles) if (!placement.Exists(handle)) throw new WindowsOperationException("Window no longer exists; not arranged.");
        var layout = Layout(placement.WorkArea(handles[0]), mode, percent);
        bool changed = false;
        try {
            foreach (long handle in handles) {
                token.ThrowIfCancellationRequested();
                if (placement.IsMinimized(handle) || placement.IsMaximized(handle)) { changed = true; placement.Restore(handle); }
            }
            for (int i = 0; i < handles.Count; i++) {
                token.ThrowIfCancellationRequested();
                changed = true; placement.SetVisible(handles[i], layout[i]);
            }
            for (int i = 0; i < handles.Count; i++)
                if (!placement.Exists(handles[i]) || placement.IsMinimized(handles[i]) || placement.IsMaximized(handles[i]) || !Near(placement.GetVisible(handles[i]), layout[i]))
                    return new(AutomationStatus.Uncertain, "App did not accept the requested window layout.", true);
            return new(AutomationStatus.Verified, "Windows arranged.", true);
        } catch (Exception ex) when (changed && ex is not OperationCanceledException and not WindowsOperationException) {
            throw new WindowsOperationException("Window layout result is uncertain; not retried.", true, ex);
        }
    }

    // ---- web.search ----
    internal static string? CustomUrlError(string url) {
        url = url.Trim();
        if (url.Length == 0) return "Custom URL cannot be empty.";
        if (!url.Contains("{q}", StringComparison.Ordinal)) return "Custom URL must include {q}.";
        if (url.Any(char.IsControl)) return "Custom URL contains invalid characters.";
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return "Custom URL must use http or https.";
        if (!Uri.TryCreate(url.Replace("{q}", "x", StringComparison.Ordinal), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0) return "Custom URL is invalid.";
        return null;
    }
    internal static string SearchUrl(string site, string customUrl, string text) {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("Search text is empty; search not opened.");
        if (text.Length > 1500) throw new InvalidDataException("Search text is too long.");
        string q = Uri.EscapeDataString(text.Trim());
        string template = site switch {
            "Google Akademik" => "https://scholar.google.com/scholar?q={q}",
            "Vikipedi (tr)" => "https://tr.wikipedia.org/w/index.php?search={q}",
            "TDK Sözlük" => "https://sozluk.gov.tr/?kelime={q}",
            "özel adres" => customUrl.Trim(),
            _ => "https://www.google.com/search?q={q}"
        };
        if (site == "özel adres" && CustomUrlError(template) is { } error) throw new InvalidDataException(error);
        string url = template.Replace("{q}", q, StringComparison.Ordinal);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) throw new InvalidDataException("Invalid search URL.");
        return uri.AbsoluteUri;
    }

    // ---- web.pageInfo ----
    internal static bool IsBrowser(string executablePath) => Path.GetFileNameWithoutExtension(executablePath) is { } name && new[] { "msedge", "chrome", "firefox" }.Contains(name, StringComparer.OrdinalIgnoreCase);
    private static readonly Regex BrandSuffix = new(@"\s[-–—]\s(?:Microsoft[​‌‍﻿\s]*Edge|Google Chrome|Mozilla Firefox)\b.*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PrivateSegment = new(@"\s[-–—]\s\[?InPrivate\]?$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static string TrimBrowserTitle(string title) {
        string trimmed = BrandSuffix.Replace(title.Trim(), "");
        return PrivateSegment.Replace(trimmed, "").Trim();
    }
    internal static bool PrivateWindow(string title) => title.Contains("InPrivate", StringComparison.OrdinalIgnoreCase) || title.Contains("Private Browsing", StringComparison.OrdinalIgnoreCase) || title.Contains("Gizli", StringComparison.OrdinalIgnoreCase);
    internal static (string Title, string Address) PageInfo(IMacroWebHost web, WindowsWindowTarget window, CancellationToken token) {
        if (!IsBrowser(window.ExecutablePath)) throw new InvalidDataException("Target window must be Edge, Chrome, or Firefox.");
        string raw = web.WindowTitle(window.Handle) ?? throw new WindowsOperationException("Could not read window title.");
        string address = web.ReadAddress(window.Handle, window.ClassName, token) ?? "";
        if (address.Length == 0 || !Uri.TryCreate(address, UriKind.Absolute, out _)) throw new WindowsOperationException("Could not read page URL; not guessed.");
        // URL is never logged; only its length.
        MacroTrace.Info("step", "web.pageInfo", "Page info read.", new { titleLength = raw.Length, addressLength = address.Length, privateWindow = PrivateWindow(raw) });
        return (TrimBrowserTitle(raw), address);
    }

    // ---- screenshot.save ----
    internal static string ProtectedFolder(string folder) {
        string full = MacroFileSystem.FullPath(folder);
        try { MacroFileSystem.RecycleAllowed(full); }
        catch (InvalidDataException) { throw new InvalidDataException("Screenshots cannot be saved to a protected folder."); }
        return full;
    }
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
    internal static string ShotName(string rendered) {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new StringBuilder();
        foreach (char c in rendered.Trim()) name.Append(Array.IndexOf(invalid, c) >= 0 || c == ':' ? '-' : c);
        string result = name.ToString().Trim().TrimEnd('.', ' ');
        if (result.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) result = result[..^4].TrimEnd('.', ' ');
        if (result.Length == 0) throw new InvalidDataException("File name cannot be empty.");
        if (result.Length > 120) result = result[..120].TrimEnd('.', ' ');
        if (Reserved.Contains(result)) result += "_";
        return result;
    }
    // Appends "(2)", "(3)" on collision using CreateNew.
    internal static string SavePng(string folder, string name, byte[] png) {
        for (int n = 1; n < 1000; n++) {
            string path = Path.Combine(folder, n == 1 ? name + ".png" : $"{name} ({n}).png");
            try {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(png, 0, png.Length); return path;
            } catch (IOException) when (File.Exists(path)) { }
        }
        throw new IOException("Could not find a free file name.");
    }

    // ---- çalıştırma ----
    internal static async Task<AutomationActionResult> Execute(AutomationStep step, SystemCommandCall c, MacroValues values, IMacroLocalHost host, MacroWindowContext? context, CancellationToken token) {
        if (SystemCommandRegistry.Validate(c) is { } error) throw new InvalidDataException(error);
        if (MacroBlock5C.Handles(c.Id)) return await MacroBlock5C.Execute(step, c, values, host, context, token).ConfigureAwait(false);
        string A(string key, string fallback = "") => c.Args.GetValueOrDefault(key, fallback) is { Length: > 0 } v ? v : fallback;
        token.ThrowIfCancellationRequested();
        if (OutputPrefix(c.Id) != null && !MacroValues.ValidName(step.Output ?? "")) throw new InvalidDataException("Output variable name is missing or invalid.");
        switch (c.Id) {
            case "web.search": {
                var web = (host as IMacroWebHost) ?? throw new InvalidDataException("Web search is not supported in this environment.");
                string url = SearchUrl(A("site", "Google"), A("customUrl"), A("text"));
                try { web.OpenUrl(url); } catch (Exception ex) when (ex is not OperationCanceledException) { throw new WindowsOperationException("Could not open browser; result uncertain.", true, ex); }
                return new(AutomationStatus.Verified, "Search opened in default browser.", true);
            }
            case "window.arrange": {
                if (context == null) throw new InvalidDataException("Arranging windows requires a runtime window context.");
                var placement = (host as IMacroPlacementHost)?.Placement ?? throw new InvalidDataException("Window placement is not supported in this environment.");
                string mode = A("mode", "iki pencere"); var handles = new List<long> { (await context.ResolveReference(A("window1"), token).ConfigureAwait(false)).Handle };
                if (mode == "iki pencere") handles.Add((await context.ResolveReference(A("window2"), token).ConfigureAwait(false)).Handle);
                return Arrange(placement, handles, mode, int.TryParse(A("ratio", "50"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ratio) ? ratio : 50, token);
            }
            case "web.pageInfo": {
                var web = (host as IMacroWebHost) ?? throw new InvalidDataException("Page info is not supported in this environment.");
                var window = context?.Current ?? throw new InvalidDataException("No target browser window.");
                var (title, address) = await Task.Run(() => PageInfo(web, window, token), token).ConfigureAwait(false);
                values.Set(step.Output!, title); values.Set(AddressName(step.Output!), address);
                return new(AutomationStatus.Verified, "Page title and URL read.") { Value = title };
            }
            case "screenshot.save": {
                var screen = (host as IMacroScreenHost) ?? throw new InvalidDataException("Screenshots are not supported in this environment.");
                string folder = ProtectedFolder(A("folder")); if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Folder not found.");
                string name = ShotName(A("name").Length > 0 ? A("name") : values.Render(DefaultShotName));
                long? handle = null;
                if (A("target", "pencere") == "pencere") handle = (context?.Current ?? throw new InvalidDataException("No window available to capture.")).Handle;
                byte[] png = await Task.Run(() => screen.CapturePng(handle), token).ConfigureAwait(false);
                if (png.Length == 0) throw new IOException("Could not capture screenshot.");
                token.ThrowIfCancellationRequested();
                string path;
                try { path = SavePng(folder, name, png); } catch (Exception ex) when (ex is not OperationCanceledException) { throw new WindowsOperationException("Could not write screenshot file: " + ex.Message, false, ex); }
                values.Set(step.Output!, path);
                return new(AutomationStatus.Verified, "Screenshot saved.", true) { Value = path };
            }
        }
        throw new InvalidDataException("Local command not found.");
    }
}

// Gerçek Win32 uygulamaları.
internal sealed class Win32WindowPlacement : IWindowPlacement
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int command);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out Rect rect, int size);
    public bool Exists(long handle) => IsWindow((IntPtr)handle);
    public bool IsMinimized(long handle) => IsIconic((IntPtr)handle);
    public bool IsMaximized(long handle) => Win32SharedNative.IsZoomed((IntPtr)handle);
    public void Restore(long handle) { ShowWindow((IntPtr)handle, 9); System.Threading.Thread.Sleep(150); }
    public Rectangle WorkArea(long handle) {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        IntPtr monitor = Win32SharedNative.MonitorFromWindow((IntPtr)handle, 2);
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) throw new WindowsOperationException("Could not read monitor work area.");
        return Rectangle.FromLTRB(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
    }
    private static (Rectangle Window, Rectangle Frame) Read(long handle) {
        if (!GetWindowRect((IntPtr)handle, out var window)) throw new WindowsOperationException("Could not read window bounds.");
        var frame = window;
        if (DwmGetWindowAttribute((IntPtr)handle, 9, out var extended, Marshal.SizeOf<Rect>()) == 0) frame = extended;
        return (Rectangle.FromLTRB(window.Left, window.Top, window.Right, window.Bottom), Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom));
    }
    public Rectangle GetVisible(long handle) => Read(handle).Frame;
    public void SetVisible(long handle, Rectangle rectangle) {
        var (window, frame) = Read(handle);
        int left = frame.Left - window.Left, top = frame.Top - window.Top, right = window.Right - frame.Right, bottom = window.Bottom - frame.Bottom;
        if (!SetWindowPos((IntPtr)handle, IntPtr.Zero, rectangle.X - left, rectangle.Y - top, rectangle.Width + left + right, rectangle.Height + top + bottom, 0x0004 | 0x0010)) // NOZORDER | NOACTIVATE
            throw new WindowsOperationException("Could not reposition window.");
    }
}

internal static class DesktopScreenCapture
{
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    internal static byte[] CapturePng(long? windowHandle) {
        using var stream = new MemoryStream();
        if (windowHandle is { } handle) {
            var window = (IntPtr)handle;
            if (IsIconic(window)) throw new WindowsOperationException("Window is minimized; screenshot skipped.");
            if (!GetWindowRect(window, out var raw)) throw new WindowsOperationException("Could not read window size.");
            var area = Rectangle.FromLTRB(raw.Left, raw.Top, raw.Right, raw.Bottom);
            if (area.Width <= 0 || area.Height <= 0 || area.Width * (long)area.Height > 64_000_000) throw new WindowsOperationException("Window size is invalid for capture.");
            using var bitmap = new Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap)) {
                IntPtr dc = g.GetHdc();
                try { if (!Win32SharedNative.PrintWindow(window, dc, 2)) throw new WindowsOperationException("Could not capture window image."); } // PW_RENDERFULLCONTENT
                finally { g.ReleaseHdc(dc); }
            }
            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        } else {
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? throw new WindowsOperationException("Could not read screen bounds.");
            using var bitmap = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap)) g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        }
        return stream.ToArray();
    }
}

// Tarayıcı adresi: mevcut web seçici altyapısındaki gibi pencerenin web belgesinin (Document) Value değeri; ayrı bir MTA iş parçacığında kısa ömürlü UIA.
internal static class BrowserPageReader
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
    internal static string? Title(long handle) {
        int length = GetWindowTextLength((IntPtr)handle); if (length <= 0) return null;
        var text = new StringBuilder(length + 2); GetWindowText((IntPtr)handle, text, text.Capacity); return text.ToString();
    }
    internal static string? Address(long handle, string className, CancellationToken token) {
        string? result = null; Exception? failure = null;
        var thread = new Thread(() => {
            try {
                using var automation = new FlaUI.UIA3.UIA3Automation();
                var root = automation.FromHandle((IntPtr)handle);
                ChromiumAccessibility.Wake((IntPtr)handle, className, new ChromiumAccessibility.Native(), wake => {
                    wake.ThrowIfCancellationRequested();
                    return root.FindAllDescendants(automation.ConditionFactory.ByControlType(FlaUI.Core.Definitions.ControlType.Document)).Length;
                }, token);
                foreach (var document in root.FindAllDescendants(automation.ConditionFactory.ByControlType(FlaUI.Core.Definitions.ControlType.Document))) {
                    token.ThrowIfCancellationRequested();
                    string? value = document.Patterns.Value.PatternOrDefault?.Value.Value;
                    if (!string.IsNullOrEmpty(value) && Uri.TryCreate(value, UriKind.Absolute, out _)) { result = value; return; }
                }
            } catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.MTA); thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(8))) throw new WindowsOperationException("Sayfa adresi zamanında okunamadı.");
        if (failure is OperationCanceledException) throw failure;
        return result;
    }
}
