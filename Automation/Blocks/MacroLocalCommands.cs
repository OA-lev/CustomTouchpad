using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CustomTouchpad;

internal interface IMacroLocalHost
{
    string? ClipboardText();
    void SetClipboard(string text);
    Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token);
    void Notify(string title, string text);
    void Open(string path, string arguments);
    string? ForegroundApp();
}
internal interface IMacroClipboardFileHost { void SetClipboardFile(string path); }

internal static class MacroLocalCommands
{
    internal static readonly SystemCommandInfo[] Commands = new SystemCommandInfo[] {
        Info("text.template", "Text", "Text template", "Combines fixed text and {{variable}} placeholders into a new text variable without typing into an app.", P("template", "Template")),
        Info("text.clean", "Text", "Clean text", "Removes extra spaces, broken line breaks, and line-end hyphens into a variable without changing the clipboard.", P("value", "Text"), new("mode", "Action", "choice", true, new[] { "satırları birleştir", "fazla boşluk", "satır sonu tireyi birleştir", "hepsi" })),
        Info("clipboard.read", "Windows Clipboard", "Read text from Windows Clipboard", "Reads the current text from the Windows Clipboard into this step's output variable."),
        Info("clipboard.setText", "Windows Clipboard", "Copy to Windows Clipboard", "Writes text, a variable, or a file path to the Windows Clipboard so you can paste it with Ctrl+V.", new("mode", "Content type", "choice", false, new[] { "Metin / Değişken", "Dosya (Ctrl+V ile yapıştır)" }), P("text", "Text or file path")),
        Info("ask.text", "Prompts & Alerts", "Ask for text", "Shows an input dialog while running and stores the answer in a variable (Cancel stops the macro).", P("soru", "Question"), P("varsayılan", "Default")),
        Info("ask.choice", "Prompts & Alerts", "Ask to choose", "Shows a dropdown list while running and stores the selected option (one option per line).", P("soru", "Question"), P("seçenekler", "Options (one per line)")),
        Info("notify.show", "Prompts & Alerts", "Show notification", "Shows a brief corner notification with no output variable.", P("başlık", "Title"), P("metin", "Message")),
        Info("file.appendText", "Files", "Append line to file", "Appends text as a new line to a .txt, .md, or .csv file (creates the file if missing).", new("path", "File", "file", true), P("text", "Text")),
        Info("open.app", "System & Power", "Launch app", "Starts an executable (.exe) from its full path with optional launch arguments.", new("path", "App", "file", true), P("args", "Launch arguments (optional)")),
        Info("app.pauseMode", "System & Power", "Pause / resume CustomTouchpad", "Pauses CustomTouchpad, switches it to Command mode, or toggles between them.", new SystemCommandParam("action", "Action", "choice", false, new[] { "değiştir", "duraklat", "uyandır" })),
        Info("app.gestureMode", "System & Power", "Enter Gesture Mode", "Arms one-shot gesture drawing in Hybrid Frame mode."),
        Info("flow.stop", "Flow", "Stop macro", "Ends the macro cleanly at this step with an optional note.", P("mesaj", "Message"))
    }.Concat(MacroFileSystem.Commands).Concat(MacroBlock4.Commands).Concat(MacroBlock4B.Commands).Concat(MacroBlock5.Commands).Concat(MacroBlock5B.Commands).Concat(MacroBlock5C.Commands).Concat(MacroBlock6A.Commands).Concat(MacroBlock6B.Commands).Concat(MacroBlock6C.Commands).ToArray();
    private static SystemCommandParam P(string id, string label) => new(id, label, "text", false);
    private static SystemCommandInfo Info(string id, string cat, string title, string description, params SystemCommandParam[] p) => new(id, cat, title, description, p);
    internal static bool IsLocal(string id) => Commands.Any(c => c.Id == id);
    internal static bool Handles(string text) => SystemCommandCall.TryParse(text, out var c, out _) && Commands.Any(x => x.Id == c.Id);
    internal static string? OutputPrefix(string command) => MacroBlock6A.OutputPrefix(command) ?? MacroBlock6B.OutputPrefix(command) ?? MacroBlock6C.OutputPrefix(command) ?? command switch { "text.template" or "text.clean" => "metin", "ask.text" => "yanıt", "ask.choice" => "seçim", "clipboard.read" => "pano", "script.powershell" => "çıktı", "file.copy" or "file.move" or "file.rename" or "file.newest" => "dosya", _ => MacroBlock4.OutputPrefix(command) };
    internal static string Clean(string value, string mode) {
        string text = value.Replace("\r\n", "\n").Replace('\r', '\n');
        if (mode is "satır sonu tireyi birleştir" or "hepsi") text = Regex.Replace(text, @"(?<=\p{L})-\n[ \t]*(?=\p{L})", "");
        if (mode is "satırları birleştir" or "hepsi") text = string.Concat(Regex.Split(text, @"(\n[ \t]*\n(?:[ \t]*\n)*)").Select((part, i) => i % 2 == 0 ? part.Replace('\n', ' ') : part));
        if (mode is "fazla boşluk" or "hepsi") text = Regex.Replace(text, @"[ \t]+", " ");
        return text;
    }
    internal static async Task<AutomationActionResult> Execute(AutomationStep step, MacroValues values, IMacroLocalHost host, Action suspend, Action restart, CancellationToken token) {
        if (!SystemCommandCall.TryParse(step.Text, out var c, out _)) throw new InvalidDataException("Could not parse command.");
        string A(string key) => c.Args.GetValueOrDefault(key, "");
        string? output = null; bool changed = false;
        token.ThrowIfCancellationRequested();
        try {
        if (MacroFileSystem.Handles(c.Id)) return await MacroFileSystem.Execute(step, c, values, token).ConfigureAwait(false);
        if (MacroBlock4.Handles(c.Id)) return await MacroBlock4.Execute(step, c, values, host, token).ConfigureAwait(false);
        if (MacroBlock4B.Handles(c.Id) || MacroBlock5C.Handles(c.Id)) return await MacroBlock4B.Execute(step, c, values, host, null, token).ConfigureAwait(false);
        if (MacroBlock5.Handles(c.Id)) return await MacroBlock5.Execute(step, c, values, host, token).ConfigureAwait(false);
        if (MacroBlock5B.Handles(c.Id)) return await MacroBlock5B.Execute(step, c, values, host, token).ConfigureAwait(false);
        if (MacroBlock6A.Handles(c.Id)) return await MacroBlock6A.Execute(step, c, values, token).ConfigureAwait(false);
        if (MacroBlock6B.Handles(c.Id)) return await MacroBlock6B.Execute(step, c, values, token).ConfigureAwait(false);
        if (MacroBlock6C.Handles(c.Id)) return await MacroBlock6C.Execute(step, c, values, host, suspend, restart, token).ConfigureAwait(false);
        switch (c.Id) {
            case "text.template": output = A("template"); break;
            case "text.clean": output = Clean(A("value"), A("mode")); break;
            case "clipboard.read": output = host.ClipboardText() ?? throw new InvalidDataException("Clipboard has no text."); break;
            case "clipboard.setText":
                changed = true; var ownBackend = (host as IMacroClipboardHost)?.ClipboardBackend;
                if (A("mode").StartsWith("Dosya", StringComparison.OrdinalIgnoreCase)) {
                    string clipPath = MacroFileSystem.FullPath(A("text"));
                    if (!File.Exists(clipPath) && !Directory.Exists(clipPath)) throw new FileNotFoundException("File not found for clipboard copy: " + clipPath);
                    if (host is not IMacroClipboardFileHost fileHost) throw new InvalidOperationException("Copying files to the clipboard is not supported in this environment.");
                    if (ownBackend != null) values.Stash.BeforeOwnWrite(ownBackend);
                    fileHost.SetClipboardFile(clipPath);
                    if (ownBackend != null) values.Stash.AfterOwnWrite(ownBackend);
                } else {
                    if (ownBackend != null) values.Stash.BeforeOwnWrite(ownBackend);
                    host.SetClipboard(A("text"));
                    if (ownBackend != null) values.Stash.AfterOwnWrite(ownBackend);
                }
                break;
            case "ask.text": case "ask.choice":
                suspend();
                try {
                    var choices = c.Id == "ask.choice" ? A("seçenekler").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries) : null;
                    if (choices is { Length: 0 }) throw new InvalidDataException("At least one option is required.");
                    output = await host.Ask(A("soru"), A("varsayılan"), choices, token).ConfigureAwait(false);
                    if (output == null) return new(AutomationStatus.Stopped, "stopped: prompt cancelled");
                } finally { restart(); }
                break;
            case "notify.show": changed = true; host.Notify(A("başlık"), A("metin")); break;
            case "file.appendText":
                string path = A("path");
                if (!Path.IsPathFullyQualified(path) || path.Contains('\0') || path[2..].Contains(':') || !new[] { ".txt", ".md", ".csv" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("File must be a full .txt, .md, or .csv path.");
                changed = true;
                if (Path.GetDirectoryName(path) is { Length: > 0 } dir && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                await File.AppendAllTextAsync(path, A("text") + Environment.NewLine, new UTF8Encoding(false), token).ConfigureAwait(false); break;
            case "open.app":
                if (!Path.IsPathFullyQualified(A("path")) || !Path.GetExtension(A("path")).Equals(".exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("App must be a full .exe path.");
                changed = true; host.Open(A("path"), A("args")); break;
            case "app.pauseMode": {
                string act = A("action");
                CalismaModu nextMode = act switch {
                    "duraklat" => CalismaModu.Duraklatildi,
                    "uyandır" => CalismaModu.Etkin,
                    _ => Program.Mode == CalismaModu.Duraklatildi ? CalismaModu.Etkin : CalismaModu.Duraklatildi
                };
                Program.SetMode(nextMode, cancelRunningMacros: false);
                string msg = nextMode == CalismaModu.Duraklatildi ? "CustomTouchpad paused" : "CustomTouchpad active";
                Program.Tuval?.ShowModeBadge(nextMode);
                return new(AutomationStatus.Verified, msg, true);
            }
            case "app.gestureMode": {
                if (HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar))
                {
                    Program.HybridEngine.ArmOneShotDraw(Environment.TickCount64);
                    Program.SetStatus("Gesture mode armed: draw a shape on the touchpad.");
                    return new(AutomationStatus.Verified, "Gesture mode armed.", true);
                }
                Program.SetStatus("Gesture drawing is already always active in Full Surface mode.");
                return new(AutomationStatus.Verified, "Already in Full Surface mode.", false);
            }
            case "flow.stop": return new(AutomationStatus.Stopped, "stopped: " + A("mesaj"));
            default: throw new InvalidDataException("Local command not found.");
        }
        if (output != null) {
            if (string.IsNullOrEmpty(step.Output)) throw new InvalidDataException("Missing output variable name.");
            values.Set(step.Output, output);
        }
        return new(AutomationStatus.Verified, "Done.", changed);
        } catch (Exception ex) when (changed) { throw new WindowsOperationException("Local action result is uncertain; not retried.", true, ex); }
    }
}

internal sealed class DesktopMacroLocalHost : IMacroLocalHost, IMacroClipboardHost, IMacroClipboardFileHost, IMacroTimerHost, IMacroWebHost, IMacroScreenHost, IMacroPlacementHost, IMacroSystemInfoHost, IMacroStopwatchHost, IMacroAudioHost, IMacroSpeechHost, IMacroOverlayHost, IMacroStateHost, IMacroWorkspaceHost
{
    public IWorkspace Workspace => Win32Workspace.Instance;
    public IAudioControl Audio => RealAudioControl.Instance;
    public ISpeaker Speaker => SapiSpeaker.Instance;
    public MacroStateService States => MacroStateService.Shared;
    // Non-blocking overlay; at most one visible at a time on the foreground window's monitor.
    private static readonly MacroOverlayManager Overlays = new((text, seconds, size, position) => {
        var work = Screen.FromHandle(Win32SharedNative.GetForegroundWindow()).WorkingArea;
        return new MacroOverlayForm(text, seconds, size, position, work, w => Overlays!.Closed(w));
    });
    public void ShowOverlay(string text, int seconds, string size, string position)
    {
        if (!HasUiThread)
        {
            MacroTrace.Info("overlay", "headless.skip", "CLI/headless run: overlay skipped (no UI thread).", new { text, seconds, size, position });
            return;
        }
        if (string.Equals(position, "sağ alt", StringComparison.OrdinalIgnoreCase) && Program.Tuval is { IsDisposed: false } tuval)
        {
            tuval.ShowCornerPill(text);
            return;
        }
        Ui(() => { Overlays.Present(text, seconds, size, position); return true; }).GetAwaiter().GetResult();
    }
    public ISystemInfo SystemInfo => RealSystemInfo.Instance;
    public MacroStopwatchService Stopwatches => MacroStopwatchService.Shared;
    public IWindowPlacement Placement { get; } = new Win32WindowPlacement();
    public void OpenUrl(string url) { using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
    public string? WindowTitle(long handle) => BrowserPageReader.Title(handle);
    public string? ReadAddress(long handle, string className, CancellationToken token) => BrowserPageReader.Address(handle, className, token);
    public byte[] CapturePng(long? windowHandle) => DesktopScreenCapture.CapturePng(windowHandle);
    public IClipboardBackend ClipboardBackend => ClipboardEngine.Service.Backend;
    public MacroTimerService Timers => SharedTimers;
    // Timers live only while N runs; the notification path is the same non-activating toast as notify.show.
    internal static readonly MacroTimerService SharedTimers = new(() => DateTime.UtcNow, MacroTimerService.RealSchedule, entry => {
        new DesktopMacroLocalHost().Notify("Timer", entry.Message);
        if (entry.Sound) System.Media.SystemSounds.Asterisk.Play();
    });
    // Clipboard and dialogs belong to the application's existing UI thread; CLI runs fall back to a dedicated STA thread.
    private static Task<T> RunOnStaThread<T>(Func<T> action)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(action()); }
            catch (Exception ex) { done.SetException(ex); }
        })
        { IsBackground = true, Name = "CLI Clipboard STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
    private static bool HasUiThread => Program.Tuval is { IsDisposed: false, IsHandleCreated: true };
    private static Task<T> Ui<T>(Func<T> action) {
        var ui = Program.Tuval;
        if (ui == null || ui.IsDisposed || !ui.IsHandleCreated) throw new InvalidOperationException("UI is not ready.");
        if (!ui.InvokeRequired) return Task.FromResult(action());
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.BeginInvoke(new Action(() => { try { done.SetResult(action()); } catch (Exception ex) { done.SetException(ex); } })); return done.Task;
    }
    private static Task<T> UiOrSta<T>(Func<T> action) => HasUiThread ? Ui(action) : RunOnStaThread(action);
    public string? ClipboardText()
    {
        if (!Win32ClipboardBackend.TryReadUnicodeTextRespectingPrivacy(out string? text, out bool isPrivate))
            return null;
        if (isPrivate)
        {
            MacroTrace.Warn("clipboard", "clipboard.privacy-blocked", "Gizli işaretli pano içeriği makro tarafından okunmadı.");
            return null;
        }
        return text;
    }
    public void SetClipboard(string text) => UiOrSta(() => { if (text.Length == 0) Clipboard.Clear(); else Clipboard.SetText(text); return true; }).GetAwaiter().GetResult();
    public void SetClipboardFile(string path) => UiOrSta(() => {
        var list = new System.Collections.Specialized.StringCollection { path };
        Clipboard.SetFileDropList(list);
        return true;
    }).GetAwaiter().GetResult();
    public Task<string?> Ask(string question, string initial, string[]? choices, CancellationToken token) => Ui(() => {
        var previous = Win32SharedNative.GetForegroundWindow(); IntPtr dialog = IntPtr.Zero;
        try {
            using var form = new Form { Text = "Macro prompt", Size = new(440, 240), BackColor = UiTheme.Back, ForeColor = UiTheme.Text, Font = UiTheme.Body, StartPosition = FormStartPosition.CenterScreen, MinimizeBox = false, MaximizeBox = false };
            var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new(16), WrapContents = false };
            layout.Controls.Add(new Label { Text = question, AutoSize = true, MaximumSize = new(390, 0) });
            Control input = choices == null ? new TextBox { Text = initial, Width = 380, AccessibleName = "Answer" } : new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 380, AccessibleName = "Choice" };
            if (input is ComboBox combo) { combo.Items.AddRange(choices!); combo.SelectedIndex = 0; }
            layout.Controls.Add(input);
            var ok = UiTheme.Primary("OK", "macroAskOk"); var cancel = UiTheme.Secondary("Cancel", "macroAskCancel");
            ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
            layout.Controls.Add(ok); layout.Controls.Add(cancel); form.AcceptButton = ok; form.CancelButton = cancel; form.Controls.Add(layout);
            using var registration = TestHookQuestions.Register(question, new[] { "OK", "Cancel" }, i => { form.DialogResult = i == 0 ? DialogResult.OK : DialogResult.Cancel; form.Close(); });
            using var cancellation = token.Register(() => { if (form.IsHandleCreated) form.BeginInvoke(new Action(form.Close)); });
            dialog = form.Handle;
            token.ThrowIfCancellationRequested();
            return form.ShowDialog(Program.Tuval) == DialogResult.OK ? input.Text : null;
        } finally { if (previous != IntPtr.Zero) WindowsRunWindowState.ReturnForeground(previous, () => Win32SharedNative.GetForegroundWindow() == dialog || Win32SharedNative.GetForegroundWindow() == Program.Tuval.Handle); }
    });
    public void Notify(string title, string text)
    {
        if (!HasUiThread)
        {
            MacroTrace.Info("notify", "headless.skip", "CLI/headless run: notification skipped (no UI thread).", new { title, text });
            return;
        }
        Ui(() => { var f = new MacroToast(title, text); f.Show(); return true; }).GetAwaiter().GetResult();
    }
    public void Open(string path, string arguments) {
        var target = new WindowsWindowTarget(0, 0, 0, path, "", "");
        new WindowsProcessLauncher().Start(WindowsLaunchOptions.StartInfo(target, arguments));
    }
    public string? ForegroundApp() { try { GetWindowThreadProcessId(Win32SharedNative.GetForegroundWindow(), out uint id); using var p = Process.GetProcessById((int)id); return p.ProcessName + ".exe"; } catch { return null; } }
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint id);
}
internal sealed class MacroToast : Form
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 4000 };
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000; return p; } }
    internal MacroToast(string title, string text) {
        Text = title; ShowInTaskbar = false; FormBorderStyle = FormBorderStyle.None; TopMost = true;
        BackColor = UiTheme.CardBg; ForeColor = UiTheme.Text; Size = new(340, 130); StartPosition = FormStartPosition.Manual;
        var area = Screen.PrimaryScreen!.WorkingArea; Location = new(area.Right - Width - 16, area.Bottom - Height - 16);
        Controls.Add(new Label { Dock = DockStyle.Fill, Text = title + Environment.NewLine + text, Padding = new(12), Font = UiTheme.Body });
        _timer.Tick += (_, _) => Close(); Shown += (_, _) => _timer.Start(); FormClosed += (_, _) => _timer.Dispose();
    }
}
