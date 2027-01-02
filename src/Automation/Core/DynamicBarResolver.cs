#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

public enum DynamicBarActionKind
{
    BrowserTab,
    MediaSeek,
    EditorTab,
    NavigateBackForward
}

public sealed record DynamicBarPlan(
    DynamicBarActionKind Kind,
    string HudTitle,
    string LeftLabel,
    string RightLabel);

/// <summary>Context resolver for top/bottom dynamic horizontal rails: maps the foreground executable to tab switching, media seeking, or back/forward navigation.</summary>
internal static class DynamicBarResolver
{
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc"
    };

    private static readonly HashSet<string> MediaApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "vlc", "mpv", "mpc-hc64", "mpc-hc", "mpc-be64", "potplayermini64", "potplayer", "wmplayer", "spotify"
    };

    private static readonly HashSet<string> Editors = new(StringComparer.OrdinalIgnoreCase)
    {
        "code", "devenv", "rider64", "idea64", "notepad++", "sublime_text", "cursor", "windsurf", "excel"
    };

    public static DynamicBarPlan ResolveForExecutable(string? executablePath, bool hasActivePlayingBrowserSession = false)
    {
        string name = string.IsNullOrWhiteSpace(executablePath)
            ? string.Empty
            : Path.GetFileNameWithoutExtension(executablePath.Trim());

        if (Browsers.Contains(name))
        {
            return hasActivePlayingBrowserSession
                ? new(DynamicBarActionKind.MediaSeek, "DYNAMIC BAR • SEEK", "Seek back", "Seek forward")
                : new(DynamicBarActionKind.BrowserTab, "DYNAMIC BAR • TABS", "Previous tab", "Next tab");
        }

        if (MediaApps.Contains(name))
            return new(DynamicBarActionKind.MediaSeek, "DYNAMIC BAR • SEEK", "Seek back", "Seek forward");

        if (Editors.Contains(name))
            return new(DynamicBarActionKind.EditorTab, "DYNAMIC BAR • TABS", "Previous tab", "Next tab");

        return new(DynamicBarActionKind.NavigateBackForward, "DYNAMIC BAR • NAVIGATE", "Back", "Forward");
    }

    public static DynamicBarPlan ResolveForeground(string? executablePathOverride = null)
    {
        string? exe = executablePathOverride ?? ForegroundContextReader.Capture().ExecutablePath;
        string name = string.IsNullOrWhiteSpace(exe)
            ? string.Empty
            : Path.GetFileNameWithoutExtension(exe.Trim());
        bool browserPlaying = Browsers.Contains(name) && MediaSessionResolver.TryHasPlayingSessionForProcess(name);
        return ResolveForExecutable(exe, browserPlaying);
    }

    internal static (ushort[] Modifiers, ushort MainKey, bool Extended) ResolveFallbackKeyCombo(
        DynamicBarActionKind kind, string? executablePath, SwipeDirection direction)
    {
        bool right = direction == SwipeDirection.Right;
        string name = string.IsNullOrWhiteSpace(executablePath)
            ? string.Empty
            : Path.GetFileNameWithoutExtension(executablePath.Trim());

        return kind switch
        {
            DynamicBarActionKind.BrowserTab => (
                right ? new[] { VK_LCONTROL } : new[] { VK_LCONTROL, VK_LSHIFT },
                VK_TAB,
                false),
            DynamicBarActionKind.MediaSeek => (
                name.Equals("spotify", StringComparison.OrdinalIgnoreCase)
                    ? new[] { VK_LSHIFT }
                    : Array.Empty<ushort>(),
                right ? VK_RIGHT : VK_LEFT,
                true),
            DynamicBarActionKind.EditorTab => (
                new[] { VK_LCONTROL },
                right ? VK_NEXT : VK_PRIOR,
                true),
            _ => (
                new[] { VK_LMENU },
                right ? VK_RIGHT : VK_LEFT,
                true)
        };
    }

    public static bool Execute(SwipeDirection direction, bool isDiagnostic, out DynamicBarPlan plan)
        => Execute(direction, isDiagnostic, executablePathOverride: null, out plan, seekMultiplier: 1);

    public static bool Execute(SwipeDirection direction, bool isDiagnostic, string? executablePathOverride, out DynamicBarPlan plan, int seekMultiplier = 1)
    {
        string? exe = executablePathOverride ?? ForegroundContextReader.Capture().ExecutablePath;
        plan = ResolveForeground(exe);
        if (direction is not (SwipeDirection.Left or SwipeDirection.Right))
            return false;

        if (isDiagnostic)
            return false;

        bool right = direction == SwipeDirection.Right;
        int mult = Math.Clamp(seekMultiplier, 1, 8);
        var kind = plan.Kind;
        if (kind == DynamicBarActionKind.MediaSeek)
        {
            string procName = string.IsNullOrWhiteSpace(exe)
                ? string.Empty
                : Path.GetFileNameWithoutExtension(exe.Trim());
            var fallback = ResolveFallbackKeyCombo(kind, exe, direction);
            int fallbackRepeats = Math.Clamp(mult, 1, 4);
            IntPtr origHwnd = Win32SharedNative.GetForegroundWindow();
            _ = Task.Run(async () =>
            {
                bool smtcHandled = false;
                try
                {
                    using var cts = new CancellationTokenSource(400);
                    var res = await BlueprintMediaProvider.TrySeekForProcessAsync(
                        string.IsNullOrWhiteSpace(procName) ? null : procName,
                        right ? 5 * mult : -5 * mult,
                        cts.Token).ConfigureAwait(false);
                    smtcHandled = res.Status == AutomationStatus.Verified;
                }
                catch { }

                if (!smtcHandled && (origHwnd == IntPtr.Zero || Win32SharedNative.GetForegroundWindow() == origHwnd))
                {
                    for (int i = 0; i < fallbackRepeats; i++)
                        SendCombo(fallback.Modifiers, fallback.MainKey, fallback.Extended);
                }
            });
            return true;
        }

        var combo = ResolveFallbackKeyCombo(kind, exe, direction);
        return SendCombo(combo.Modifiers, combo.MainKey, combo.Extended);
    }

    private static bool SendCombo(ushort[] modifiers, ushort mainKey, bool mainExtended)
    {
        var inputs = new List<INPUT>(modifiers.Length * 2 + 2);
        foreach (ushort mod in modifiers)
            inputs.Add(CreateKey(mod, keyUp: false, extended: false));

        inputs.Add(CreateKey(mainKey, keyUp: false, extended: mainExtended));
        inputs.Add(CreateKey(mainKey, keyUp: true, extended: mainExtended));

        for (int i = modifiers.Length - 1; i >= 0; i--)
            inputs.Add(CreateKey(modifiers[i], keyUp: true, extended: false));

        var arr = inputs.ToArray();
        uint sent = SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
        return sent == (uint)arr.Length;
    }

    private static INPUT CreateKey(ushort vk, bool keyUp, bool extended)
    {
        uint flags = 0;
        if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= KEYEVENTF_KEYUP;
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = (IntPtr)unchecked((long)TouchpadClickGuard.RadialInjectedExtraInfo)
                }
            }
        };
    }

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private const ushort VK_TAB = 0x09;
    private const ushort VK_PRIOR = 0x21; // PageUp
    private const ushort VK_NEXT = 0x22;  // PageDown
    private const ushort VK_LEFT = 0x25;
    private const ushort VK_RIGHT = 0x27;
    private const ushort VK_LSHIFT = 0xA0;
    private const ushort VK_LCONTROL = 0xA2;
    private const ushort VK_LMENU = 0xA4;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }
}
