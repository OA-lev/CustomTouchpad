using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace CustomTouchpad;

public sealed record CursorContextInfo(
    string ProcessName,
    string? ControlType,
    string? ElementName,
    string? WindowTitle,
    IReadOnlyList<string> ExplorerSelectedPaths);

public static class CursorContextInspector
{
    public static string FriendlyControlType(string? raw) => (raw ?? "").Trim() switch
    {
        "Hyperlink" => "Link",
        "Edit" => "Text box",
        "Document" => "Page",
        "Image" => "Image",
        "ListItem" => "List item",
        "TreeItem" => "Tree item",
        "Button" => "Button",
        "TabItem" => "Tab",
        "Text" => "Text",
        "Pane" => "Pane",
        "MenuItem" => "Menu item",
        "DataItem" => "Row",
        "" => "",
        var other => other
    };

    public static CursorContextInfo InspectAt(Point screenPoint)
    {
        IntPtr fgHwnd = Win32SharedNative.GetForegroundWindow();
        string procName = "";
        string title = "";
        try
        {
            if (fgHwnd != IntPtr.Zero)
            {
                GetWindowThreadProcessId(fgHwnd, out uint pid);
                if (pid != 0)
                {
                    using var p = Process.GetProcessById(checked((int)pid));
                    procName = p.ProcessName;
                }
                var sb = new StringBuilder(256);
                if (GetWindowText(fgHwnd, sb, sb.Capacity) > 0)
                    title = sb.ToString();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("context", "inspect.foreground", "Could not read foreground window info.", error: ex);
        }

        string? controlType = null;
        string? elemName = null;
        try
        {
            using var automation = new UIA3Automation();
            var elem = automation.FromPoint(screenPoint);
            if (elem != null)
            {
                try { controlType = FriendlyControlType(elem.Properties.ControlType.ValueOrDefault.ToString()); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Limited("context", "inspect.uia-type", "Could not read element control type.", error: ex);
                }
                try { elemName = elem.Properties.Name.ValueOrDefault; }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Limited("context", "inspect.uia-name", "Could not read element name.", error: ex);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("context", "inspect.uia", "Could not inspect UIA element under cursor.", error: ex);
        }

        IReadOnlyList<string> selectedPaths = Array.Empty<string>();
        if (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase) && fgHwnd != IntPtr.Zero)
            selectedPaths = GetForegroundExplorerSelectedPaths(fgHwnd);

        return new CursorContextInfo(procName, controlType, elemName, title, selectedPaths);
    }

    public static IReadOnlyList<string> GetForegroundExplorerSelectedPaths(IntPtr foregroundHwnd)
    {
        if (foregroundHwnd == IntPtr.Zero) return Array.Empty<string>();
        var list = new List<string>();
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return list;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return list;
            dynamic windows = shell.Windows();
            int count = (int)windows.Count;
            long target = foregroundHwnd.ToInt64();
            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic win = windows.Item(i);
                    if (win == null) continue;
                    long winHwnd = Convert.ToInt64(win.HWND);
                    if (winHwnd != target) continue;
                    dynamic doc = win.Document;
                    dynamic items = doc.SelectedItems();
                    int itemCount = (int)items.Count;
                    for (int j = 0; j < itemCount; j++)
                    {
                        try
                        {
                            dynamic item = items.Item(j);
                            string? path = item?.Path as string;
                            if (!string.IsNullOrWhiteSpace(path))
                                list.Add(path);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            MacroTrace.Warn("context", "explorer.selection-item", "Could not read Explorer selected item path.", error: ex);
                        }
                    }
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Warn("context", "explorer.selection-window", "Could not read Explorer window selection.", error: ex);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Warn("context", "explorer.selection", "Could not query Explorer COM selection.", error: ex);
        }
        return list;
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
}

public static class ContextActionExecutor
{
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_ESCAPE = 0x1B;
    private const uint SHOP_FILEPATH = 0x00000002;
    private static readonly System.Globalization.CultureInfo TurkishCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");

    public static async Task<AutomationActionResult> ExecuteAsync(
        string strategy,
        string menuPath,
        string acceleratorKey,
        string shellVerb,
        CancellationToken token)
    {
        if (WindowGeometryInspector.IsFullscreenD3DGameActive())
            return new AutomationActionResult(AutomationStatus.Failed, "Fullscreen game detected; right-click action was skipped.");

        string mode = (strategy ?? "Otomatik").Trim();
        bool isAuto = mode.Equals("Otomatik", StringComparison.OrdinalIgnoreCase) || mode.Equals("Auto", StringComparison.OrdinalIgnoreCase);
        bool wantShortcut = isAuto || mode.Equals("Doğrudan kısayol", StringComparison.OrdinalIgnoreCase) || mode.Equals("DirectShortcut", StringComparison.OrdinalIgnoreCase);
        bool wantVerb = isAuto || mode.Equals("Explorer komutu", StringComparison.OrdinalIgnoreCase) || mode.Equals("ExplorerShellVerb", StringComparison.OrdinalIgnoreCase);
        bool wantMenu = isAuto || mode.Equals("Menüden tıkla", StringComparison.OrdinalIgnoreCase) || mode.Equals("LiveMenuUiaReplay", StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(menuPath) && string.IsNullOrWhiteSpace(acceleratorKey) && string.IsNullOrWhiteSpace(shellVerb))
            return new AutomationActionResult(AutomationStatus.Unsupported, "Enter at least one menu path, shortcut, or Explorer command.");

        // Tier 1a: Direct shortcut (menu-free)
        if (wantShortcut && !string.IsNullOrWhiteSpace(acceleratorKey))
        {
            if (TargetShortcut.TryParse(acceleratorKey.Trim(), out var strokes, out string err))
            {
                SendStrokes(strokes);
                return new AutomationActionResult(AutomationStatus.Verified, $"Direct shortcut sent: {acceleratorKey.Trim()}");
            }
            if (!isAuto)
                return new AutomationActionResult(AutomationStatus.Unsupported, $"Invalid shortcut: {err}");
        }

        // Tier 1b: Explorer static shell verb (menu-free, zero clipboard pollution)
        IntPtr fgHwnd = Win32SharedNative.GetForegroundWindow();
        if (wantVerb && !string.IsNullOrWhiteSpace(shellVerb))
        {
            bool isExplorer = IsExplorerWindow(fgHwnd);
            if (isExplorer || !isAuto)
            {
                var paths = CursorContextInspector.GetForegroundExplorerSelectedPaths(fgHwnd);
                if (paths.Count == 0)
                {
                    if (!isAuto)
                        return new AutomationActionResult(AutomationStatus.Failed, "No file or folder is selected in Explorer.");
                }
                else
                {
                    string verb = shellVerb.Trim();
                    bool invoked = false;
                    string? lastError = null;
                    if (verb.Equals("properties", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            invoked = SHObjectProperties(fgHwnd, SHOP_FILEPATH, paths[0], null);
                        }
                        catch (Exception ex)
                        {
                            lastError = ex.Message;
                        }
                        if (!invoked)
                        {
                            invoked = TryInvokeShellVerbCom(paths[0], "properties");
                        }
                    }
                    else
                    {
                        try
                        {
                            var psi = new ProcessStartInfo
                            {
                                FileName = paths[0],
                                Verb = verb,
                                UseShellExecute = true
                            };
                            Process.Start(psi);
                            invoked = true;
                        }
                        catch (Exception ex)
                        {
                            lastError = ex.Message;
                            invoked = TryInvokeShellVerbCom(paths[0], verb);
                        }
                    }
                    if (invoked)
                    {
                        return new AutomationActionResult(
                            AutomationStatus.Verified,
                            $"Explorer command ran: {verb} ({Path.GetFileName(paths[0])})");
                    }
                    if (!isAuto)
                    {
                        return new AutomationActionResult(
                            AutomationStatus.Failed,
                            string.IsNullOrWhiteSpace(lastError)
                                ? $"Explorer command failed: {verb}"
                                : $"Explorer command failed: {lastError}");
                    }
                }
            }
        }

        // Tier 2: Live context menu UIA replay with clean Esc dismiss
        if (wantMenu && !string.IsNullOrWhiteSpace(menuPath))
        {
            var segments = menuPath
                .Split('>', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                return new AutomationActionResult(AutomationStatus.Unsupported, "Menu path is empty.");

            var knownMenus = CaptureVisiblePopupMenus();
            VisualNative.Button("Right", true);
            VisualNative.Button("Right", false);

            try
            {
                using var automation = new UIA3Automation();
                var cf = automation.ConditionFactory;
                var sw = Stopwatch.StartNew();
                AutomationElement? menu = null;
                while (sw.ElapsedMilliseconds < 650)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Delay(50, token).ConfigureAwait(false);
                    try
                    {
                        menu = FindNewContextMenu(automation, cf, fgHwnd, knownMenus);
                        if (menu != null) break;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        MacroTrace.Limited("context", "menu.poll", "Transient UIA error while polling context menu.", error: ex);
                    }
                }

                if (menu == null)
                {
                    SendEscape();
                    return new AutomationActionResult(AutomationStatus.Failed, "Context menu could not be opened or detected.");
                }

                AutomationElement currentContainer = menu;
                for (int i = 0; i < segments.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string seg = segments[i];
                    var items = currentContainer.FindAllDescendants(cf.ByControlType(ControlType.MenuItem));
                    AutomationElement? match = items.FirstOrDefault(item => MatchesMenuItem(item, seg));
                    if (match == null)
                    {
                        SendEscape();
                        return new AutomationActionResult(AutomationStatus.Failed, $"'{seg}' was not found in the context menu; menu closed.");
                    }

                    bool isLeaf = i == segments.Length - 1;
                    if (isLeaf)
                    {
                        try
                        {
                            if (match.Patterns.Invoke.IsSupported)
                            {
                                match.Patterns.Invoke.Pattern.Invoke();
                                return new AutomationActionResult(AutomationStatus.Verified, $"Context menu item invoked: {menuPath.Trim()}");
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            MacroTrace.Warn("context", "menu.invoke-fallback", "Menu item UIA Invoke failed; falling back to physical click.", new { segment = seg }, ex);
                        }

                        var bounds = match.BoundingRectangle;
                        if (bounds.Width > 0 && bounds.Height > 0)
                        {
                            var pt = new Point((int)(bounds.Left + bounds.Width / 2), (int)(bounds.Top + bounds.Height / 2));
                            var vScreen = System.Windows.Forms.SystemInformation.VirtualScreen;
                            VisualNative.Move(pt, vScreen);
                            VisualNative.Button("Left", true);
                            VisualNative.Button("Left", false);
                            return new AutomationActionResult(AutomationStatus.Verified, $"Context menu item clicked: {menuPath.Trim()}");
                        }

                        SendEscape();
                        return new AutomationActionResult(AutomationStatus.Failed, $"Could not read bounds for '{seg}'; menu closed.");
                    }
                    else
                    {
                        var bounds = match.BoundingRectangle;
                        if (bounds.Width > 0 && bounds.Height > 0)
                        {
                            var pt = new Point((int)(bounds.Left + bounds.Width / 2), (int)(bounds.Top + bounds.Height / 2));
                            var vScreen = System.Windows.Forms.SystemInformation.VirtualScreen;
                            VisualNative.Move(pt, vScreen);
                        }
                        try
                        {
                            if (match.Patterns.ExpandCollapse.IsSupported)
                                match.Patterns.ExpandCollapse.Pattern.Expand();
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            MacroTrace.Limited("context", "menu.expand", "Submenu UIA Expand failed; continuing with hover wait.", error: ex);
                        }

                        var subSw = Stopwatch.StartNew();
                        AutomationElement? subMenu = null;
                        while (subSw.ElapsedMilliseconds < 400)
                        {
                            token.ThrowIfCancellationRequested();
                            await Task.Delay(50, token).ConfigureAwait(false);
                            try
                            {
                                foreach (var h in CaptureVisiblePopupMenus())
                                {
                                    if (knownMenus.Add(h))
                                    {
                                        subMenu = automation.FromHandle(h);
                                        if (subMenu != null) break;
                                    }
                                }
                                if (subMenu == null)
                                    subMenu = match.FindFirstChild(cf.ByControlType(ControlType.Menu));
                                if (subMenu == null)
                                {
                                    var desktopMenus = automation.GetDesktop().FindAllChildren(cf.ByControlType(ControlType.Menu));
                                    foreach (var candidate in desktopMenus)
                                    {
                                        if (IsSystemMenuName(candidate.Properties.Name.ValueOrDefault)) continue;
                                        var handle = candidate.Properties.NativeWindowHandle.ValueOrDefault;
                                        if (handle != IntPtr.Zero && knownMenus.Contains(handle)) continue;
                                        if (handle != IntPtr.Zero) knownMenus.Add(handle);
                                        subMenu = candidate;
                                        break;
                                    }
                                }
                                if (subMenu != null) break;
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                MacroTrace.Limited("context", "menu.sub-poll", "Transient UIA error while polling submenu.", error: ex);
                            }
                        }
                        if (subMenu != null)
                            currentContainer = subMenu;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                SendEscape();
                throw;
            }
            catch (Exception ex)
            {
                SendEscape();
                return new AutomationActionResult(AutomationStatus.Failed, $"Context menu replay failed: {ex.Message}");
            }
        }

        return new AutomationActionResult(AutomationStatus.Failed, "No suitable right-click execution method was found.");
    }

    internal static string NormalizeMenuLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Replace("&", "", StringComparison.Ordinal).Trim();
        int tabIdx = s.IndexOf('\t');
        if (tabIdx >= 0) s = s[..tabIdx].Trim();
        if (s.EndsWith("...", StringComparison.Ordinal)) s = s[..^3].Trim();
        return s;
    }

    internal static bool MatchesMenuLabel(string? candidateName, string? candidateAutoId, string targetSegment)
    {
        string targetNorm = NormalizeMenuLabel(targetSegment);
        if (targetNorm.Length == 0) return false;
        if (!string.IsNullOrWhiteSpace(candidateAutoId) && candidateAutoId.Equals(targetNorm, StringComparison.OrdinalIgnoreCase))
            return true;
        string nameNorm = NormalizeMenuLabel(candidateName);
        if (nameNorm.Length == 0) return false;
        if (nameNorm.Equals(targetNorm, StringComparison.OrdinalIgnoreCase)
            || nameNorm.StartsWith(targetNorm, StringComparison.OrdinalIgnoreCase)
            || nameNorm.Equals(targetNorm, StringComparison.CurrentCultureIgnoreCase)
            || nameNorm.StartsWith(targetNorm, StringComparison.CurrentCultureIgnoreCase))
            return true;
        var cmp = TurkishCulture.CompareInfo;
        return cmp.Compare(nameNorm, targetNorm, System.Globalization.CompareOptions.IgnoreCase) == 0
            || cmp.IsPrefix(nameNorm, targetNorm, System.Globalization.CompareOptions.IgnoreCase);
    }

    private static bool IsSystemMenuName(string? name)
    {
        string n = NormalizeMenuLabel(name);
        return n.Equals("Sistem", StringComparison.OrdinalIgnoreCase)
            || n.Equals("System", StringComparison.OrdinalIgnoreCase);
    }

    private static HashSet<IntPtr> CaptureVisiblePopupMenus()
    {
        var result = new HashSet<IntPtr>();
        try
        {
            var sb = new StringBuilder(64);
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                sb.Clear();
                if (GetClassName(h, sb, sb.Capacity) > 0 && sb.ToString() == "#32768")
                    result.Add(h);
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("context", "menu.enum-popup", "Could not enumerate popup menu windows.", error: ex);
        }
        return result;
    }

    private static AutomationElement? FindNewContextMenu(
        UIA3Automation automation,
        FlaUI.Core.Conditions.ConditionFactory cf,
        IntPtr fgHwnd,
        HashSet<IntPtr> knownMenus)
    {
        foreach (var h in CaptureVisiblePopupMenus())
        {
            if (knownMenus.Add(h))
            {
                var elem = automation.FromHandle(h);
                if (elem != null) return elem;
            }
        }

        var desktopMenus = automation.GetDesktop().FindAllChildren(cf.ByControlType(ControlType.Menu));
        foreach (var candidate in desktopMenus)
        {
            if (IsSystemMenuName(candidate.Properties.Name.ValueOrDefault)) continue;
            var handle = candidate.Properties.NativeWindowHandle.ValueOrDefault;
            if (handle != IntPtr.Zero && knownMenus.Contains(handle)) continue;
            if (handle != IntPtr.Zero) knownMenus.Add(handle);
            return candidate;
        }

        if (fgHwnd != IntPtr.Zero)
        {
            var fgElem = automation.FromHandle(fgHwnd);
            var fgMenus = fgElem?.FindAllDescendants(cf.ByControlType(ControlType.Menu));
            if (fgMenus != null)
            {
                for (int i = fgMenus.Length - 1; i >= 0; i--)
                {
                    var candidate = fgMenus[i];
                    if (IsSystemMenuName(candidate.Properties.Name.ValueOrDefault)) continue;
                    var handle = candidate.Properties.NativeWindowHandle.ValueOrDefault;
                    if (handle != IntPtr.Zero && knownMenus.Contains(handle)) continue;
                    if (handle != IntPtr.Zero) knownMenus.Add(handle);
                    return candidate;
                }
            }
        }

        return null;
    }

    internal static bool TryInvokeShellVerbCom(string fullPath, string verb)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(verb)) return false;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return false;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return false;
            string? dir = Path.GetDirectoryName(fullPath);
            string file = Path.GetFileName(fullPath);
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(file)) return false;
            dynamic? folder = shell.NameSpace(dir);
            dynamic? item = folder?.ParseName(file);
            if (item == null) return false;
            item.InvokeVerb(verb);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Warn("context", "explorer.shell-verb-com", "Shell.Application InvokeVerb failed.", new { verb }, ex);
            return false;
        }
    }

    private static bool MatchesMenuItem(AutomationElement item, string targetSegment)
    {
        string? autoId = null;
        string? name = null;
        try { autoId = item.Properties.AutomationId.ValueOrDefault; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("context", "menu.item-auto-id", "Could not read menu item AutomationId.", error: ex);
        }
        try { name = item.Properties.Name.ValueOrDefault; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("context", "menu.item-name", "Could not read menu item name.", error: ex);
        }
        return MatchesMenuLabel(name, autoId, targetSegment);
    }

    private static bool IsExplorerWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;
            using var p = Process.GetProcessById(checked((int)pid));
            return p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("context", "explorer.check", "Could not read process name.", error: ex);
            return false;
        }
    }

    private static void SendEscape()
    {
        SendStrokes(new[]
        {
            new KeyboardStroke(VK_ESCAPE, 0, false, false),
            new KeyboardStroke(VK_ESCAPE, 0, false, true)
        });
    }

    private static void SendStrokes(KeyboardStroke[] strokes)
    {
        if (strokes.Length == 0) return;
        var inputs = new INPUT[strokes.Length];
        for (int i = 0; i < strokes.Length; i++)
        {
            var s = strokes[i];
            uint flags = WindowsUiaDriver.BuildKeyboardInputFlags(s);
            inputs[i] = new INPUT
            {
                Type = INPUT_KEYBOARD,
                Data = new INPUTUNION
                {
                    Keyboard = new KEYBDINPUT
                    {
                        Vk = s.Key,
                        Scan = s.Scan,
                        Flags = flags
                    }
                }
            };
        }
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint Type; public INPUTUNION Data; }
    [StructLayout(LayoutKind.Explicit)] private struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT Mouse; [FieldOffset(0)] public KEYBDINPUT Keyboard; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public UIntPtr Extra; }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SHObjectProperties(IntPtr hwnd, uint shopObjectType, string pszObjectName, string? pszPropertyPage);
    [DllImport("user32.dll")] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
}

public sealed class ContextActionProvider : ISystemCommandProvider
{
    private readonly Func<string, Task<AutomationActionResult>> _menuLauncher;

    public ContextActionProvider(Func<string, Task<AutomationActionResult>>? menuLauncher = null)
    {
        _menuLauncher = menuLauncher ?? (filter =>
        {
            CustomContextMenuOverlay.ShowAtCursor(filter);
            return Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, "Custom context menu opened."));
        });
    }

    public IReadOnlyList<SystemCommandInfo> Commands { get; } = new[]
    {
        new SystemCommandInfo(
            "menu.show",
            "Screen & Vision",
            "Open custom context menu",
            "Opens the non-activating CustomTouchpad contextual macro menu near the cursor.",
            new[]
            {
                new SystemCommandParam("filter", "Content filter", "choice", true, new[]
                {
                    "Otomatik (aktif uygulama + genel)",
                    "Sadece bu uygulama",
                    "Tüm makrolar"
                })
            }),
        new SystemCommandInfo(
            "context.action",
            "Windows",
            "Run right-click action",
            "Tries a direct shortcut or Explorer shell verb first; falls back to opening the live right-click menu via UIA.",
            new[]
            {
                new SystemCommandParam("menuPath", "Menu path (e.g. 7-Zip > Extract Here)", "text", false),
                new SystemCommandParam("acceleratorKey", "Direct shortcut (e.g. Ctrl+C)", "text", false),
                new SystemCommandParam("shellVerb", "Explorer verb (e.g. open, properties)", "text", false),
                new SystemCommandParam("strategy", "Method", "choice", true, new[]
                {
                    "Otomatik",
                    "Menüden tıkla",
                    "Doğrudan kısayol",
                    "Explorer komutu"
                })
            })
    };

    public async Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.Id switch
        {
            "menu.show" => await _menuLauncher(call.Args.GetValueOrDefault("filter", "Otomatik (aktif uygulama + genel)")).ConfigureAwait(false),
            "context.action" => await ContextActionExecutor.ExecuteAsync(
                call.Args.GetValueOrDefault("strategy", "Otomatik"),
                call.Args.GetValueOrDefault("menuPath", ""),
                call.Args.GetValueOrDefault("acceleratorKey", ""),
                call.Args.GetValueOrDefault("shellVerb", ""),
                token).ConfigureAwait(false),
            _ => new AutomationActionResult(AutomationStatus.Unsupported, $"Unknown context command: {call.Id}")
        };
    }
}
