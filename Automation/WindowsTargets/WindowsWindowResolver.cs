using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace CustomTouchpad;

// A popup is only related to an application when its native owner chain proves it.
// A process can contain several independent windows; sharing its PID is not a binding.
internal static class WindowsWindowResolver
{
    private const int MaximumOwnerDepth = 16;
    public static IntPtr At(Point point) => Resolve(Win32SharedNative.WindowFromPoint(new Win32SharedNative.PointNative { X = point.X, Y = point.Y }));

    public static IntPtr Resolve(IntPtr window) => TryResolve(window, out var root, out _) ? root : IntPtr.Zero;

    public static bool TryResolve(IntPtr window, out IntPtr root, out string reason)
    {
        root = IntPtr.Zero;
        if (window == IntPtr.Zero || !Win32SharedNative.IsWindow(window)) { reason = "No usable application window at this point."; MacroTrace.Limited("window", "resolve-window", reason); return false; }
        IntPtr top = Win32SharedNative.GetAncestor(window, 2); // GA_ROOT, never a guessed first window from the PID.
        uint pid = GetPid(top);
        if (top == IntPtr.Zero || pid == 0) { reason = "The window's application can no longer be found."; MacroTrace.Limited("window", "window-gone", reason); return false; }
        if (pid == Environment.ProcessId) { reason = "The macro editor cannot target itself. Point at another application."; MacroTrace.Limited("window", "self-target", reason); return false; }
        root = ResolveOwnedCore(top, pid, GetClass, OwnerRoot, GetPid,
            Win32SharedNative.IsWindowVisible, item => Win32SharedNative.IsWindow(item), out reason, HostsChildProcess, ExStyle);
        if (root == IntPtr.Zero) MacroTrace.Limited("window", "owner-resolution", reason);
        return root != IntPtr.Zero;
    }

    public static IReadOnlyList<IntPtr> OwnedWindows(IntPtr main)
    {
        var result = new List<IntPtr>();
        if (main == IntPtr.Zero || Resolve(main) != main) return result;
        result.Add(main);
        EnumWindows((window, _) => {
            if (window != main && Win32SharedNative.IsWindowVisible(window) && Resolve(window) == main) result.Add(window);
            // A pathological application must not make discovery unbounded.
            return result.Count <= 64;
        }, IntPtr.Zero);
        if (result.Count > 64) throw new InvalidOperationException("Application popup limit exceeded; incomplete target list was not used.");
        return result;
    }

    // Pure owner-resolution seam used by the verification suite. Visibility determines
    // which proven owner represents the application, not whether unrelated owners are skipped.
    internal static IntPtr ResolveOwned(IntPtr root, uint pid, Func<IntPtr, string> className,
        Func<IntPtr, IntPtr> owner, Func<IntPtr, uint> processId,
        Func<IntPtr, bool>? visible = null, Func<IntPtr, bool>? eligible = null,
        Func<IntPtr, uint, bool>? hostsProcess = null, Func<IntPtr, long>? exStyle = null)
        => ResolveOwnedCore(root, pid, className, owner, processId,
            visible ?? (_ => true), eligible ?? (_ => true), out _, hostsProcess, exStyle);

    private static bool HostsChildProcess(IntPtr frame, uint childPid)
    {
        bool found = false;
        int visited = 0;
        EnumChildWindows(frame, (child, _) => {
            if (++visited > 256) return false;
            if (GetPid(child) == childPid) { found = true; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static IntPtr ResolveOwnedCore(IntPtr root, uint pid, Func<IntPtr, string> className,
        Func<IntPtr, IntPtr> owner, Func<IntPtr, uint> processId,
        Func<IntPtr, bool> visible, Func<IntPtr, bool> eligible, out string reason,
        Func<IntPtr, uint, bool>? hostsProcess = null, Func<IntPtr, long>? exStyle = null)
    {
        reason = "";
        if (root == IntPtr.Zero || pid == 0) { reason = "Application window not found."; return IntPtr.Zero; }
        var seen = new HashSet<IntPtr>();
        IntPtr highestVisible = IntPtr.Zero;
        for (int depth = 0; root != IntPtr.Zero && depth < MaximumOwnerDepth; depth++)
        {
            if (!seen.Add(root)) { reason = "Window ownership forms a cycle; target was not bound."; return IntPtr.Zero; }
            if (processId(root) != pid)
            {
                if (className(root).Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase)
                    && hostsProcess != null && hostsProcess(root, pid))
                {
                    pid = processId(root);
                }
                else
                {
                    reason = "Window ownership crosses into another process; target was not bound.";
                    return IntPtr.Zero;
                }
            }
            if (!eligible(root)) { reason = "The window is no longer available."; return IntPtr.Zero; }
            if (ExcludedClass(className(root))) { reason = "This surface is not an application window. Point inside the app."; return IntPtr.Zero; }
            if (visible(root)) highestVisible = root;
            IntPtr next = owner(root);
            if (next == IntPtr.Zero)
            {
                string currentClass = className(root);
                long currentExStyle = exStyle?.Invoke(root) ?? 0L;
                if (currentClass == "#32768" || IsTransientPopupClass(currentClass, currentExStyle))
                {
                    reason = "Could not verify menu owner; transient popup window was not selected.";
                    return IntPtr.Zero;
                }
                if (highestVisible != IntPtr.Zero) return highestVisible;
                reason = "The selected application window is not visible.";
                return IntPtr.Zero;
            }
            root = next;
        }
        reason = "Window ownership chain limit exceeded; target was not bound.";
        return IntPtr.Zero;
    }

    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase) {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "#32769", "tooltips_class32",
        "SysShadow", "IME", "MSCTFIME UI", "CiceroUIWndFrame"
    };
    private static bool ExcludedClass(string value) => ExcludedClasses.Contains(value);

    internal static bool IsTransientPopupClass(string className, long exStyle)
    {
        if (string.IsNullOrEmpty(className)) return false;
        if (className.Equals("#32768", StringComparison.OrdinalIgnoreCase)
            || className.Equals("ComboLBox", StringComparison.OrdinalIgnoreCase)
            || className.Equals("SumatraWgDefaultWinClass", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Xaml_WindowedPopupClass", StringComparison.OrdinalIgnoreCase)
            || className.Equals("SALTMPSUBFRAME", StringComparison.OrdinalIgnoreCase))
            return true;
        if (className.StartsWith("Qt", StringComparison.OrdinalIgnoreCase)
            && className.Contains("Popup", StringComparison.OrdinalIgnoreCase))
            return true;
        if (className.StartsWith("Chrome_WidgetWin_", StringComparison.OrdinalIgnoreCase)
            && (exStyle & 0x00000080L) != 0) // WS_EX_TOOLWINDOW
            return true;
        return false;
    }

    internal static IntPtr ResolveOwnerlessPopupHost(
        IntPtr popup, uint popupPid, uint popupThread,
        IntPtr threadActiveRoot, IntPtr foregroundRoot,
        IReadOnlyList<(IntPtr Handle, uint Pid, uint Thread, string ClassName, long ExStyle, bool Visible)> topWindows,
        Func<IntPtr, uint, bool>? hostsProcess = null)
    {
        bool IsValidHost(IntPtr handle, uint pid, string cls, long exStyle, bool visible)
        {
            if (handle == IntPtr.Zero || handle == popup || !visible) return false;
            if (ExcludedClass(cls) || IsTransientPopupClass(cls, exStyle)) return false;
            return pid == popupPid
                || (cls.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase)
                    && hostsProcess != null && hostsProcess(handle, popupPid));
        }

        bool CheckRootCandidate(IntPtr candidate)
        {
            if (candidate == IntPtr.Zero || candidate == popup) return false;
            for (int i = 0; i < topWindows.Count; i++)
            {
                var w = topWindows[i];
                if (w.Handle == candidate)
                    return IsValidHost(w.Handle, w.Pid, w.ClassName, w.ExStyle, w.Visible);
            }
            return false;
        }

        if (CheckRootCandidate(threadActiveRoot)) return threadActiveRoot;
        if (CheckRootCandidate(foregroundRoot)) return foregroundRoot;

        if (popupThread != 0)
        {
            for (int i = 0; i < topWindows.Count; i++)
            {
                var w = topWindows[i];
                if (w.Thread == popupThread && IsValidHost(w.Handle, w.Pid, w.ClassName, w.ExStyle, w.Visible))
                    return w.Handle;
            }
        }

        for (int i = 0; i < topWindows.Count; i++)
        {
            var w = topWindows[i];
            if (IsValidHost(w.Handle, w.Pid, w.ClassName, w.ExStyle, w.Visible))
                return w.Handle;
        }
        return IntPtr.Zero;
    }

    private static IntPtr FindOwnerlessPopupHost(IntPtr popup)
    {
        uint popupThread = Win32SharedNative.GetWindowThreadProcessId(popup, out uint popupPid);
        if (popupPid == 0) return IntPtr.Zero;
        IntPtr threadActiveRoot = IntPtr.Zero;
        if (popupThread != 0)
        {
            var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            if (GetGUIThreadInfo(popupThread, ref info) && info.Active != IntPtr.Zero)
                threadActiveRoot = Win32SharedNative.GetAncestor(info.Active, 2);
        }
        IntPtr fg = Win32SharedNative.GetForegroundWindow();
        IntPtr foregroundRoot = fg != IntPtr.Zero ? Win32SharedNative.GetAncestor(fg, 2) : IntPtr.Zero;

        var topWindows = new List<(IntPtr Handle, uint Pid, uint Thread, string ClassName, long ExStyle, bool Visible)>();
        EnumWindows((w, _) => {
            if (!Win32SharedNative.IsWindowVisible(w)) return true;
            uint t = Win32SharedNative.GetWindowThreadProcessId(w, out uint p);
            topWindows.Add((w, p, t, GetClass(w), ExStyle(w), true));
            return topWindows.Count < 512;
        }, IntPtr.Zero);

        return ResolveOwnerlessPopupHost(popup, popupPid, popupThread, threadActiveRoot, foregroundRoot, topWindows, HostsChildProcess);
    }

    // A popup's owner may be a child control (WinForms ToolStripDropDown is owned by its MenuStrip HWND
    // intermittently, audit/windows-kabul-1d/menu-tekrar-3). Ownership always continues from that child's root window.
    private static IntPtr OwnerRoot(IntPtr window)
    {
        string cls = GetClass(window);
        IntPtr owner = MenuOwner(window, cls, h => Win32SharedNative.GetWindow(h, 4), h => {
            uint thread = Win32SharedNative.GetWindowThreadProcessId(h, out _);
            var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.MenuOwner : IntPtr.Zero;
        });
        if (owner == IntPtr.Zero && IsTransientPopupClass(cls, ExStyle(window)))
            owner = FindOwnerlessPopupHost(window);
        return owner == IntPtr.Zero ? IntPtr.Zero : Win32SharedNative.GetAncestor(owner, 2); // GA_ROOT
    }
    internal static IntPtr MenuOwner(IntPtr window, string cls, Func<IntPtr, IntPtr> nativeOwner, Func<IntPtr, IntPtr> threadMenuOwner)
    {
        IntPtr owner = nativeOwner(window);
        return owner != IntPtr.Zero || cls != "#32768" ? owner : threadMenuOwner(window);
    }
    [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    private static uint GetPid(IntPtr window) { Win32SharedNative.GetWindowThreadProcessId(window, out uint pid); return pid; }
    private static string GetClass(IntPtr window) { var text = new StringBuilder(256); Win32SharedNative.GetClassName(window, text, text.Capacity); return text.ToString(); }
    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, WindowCallback callback, IntPtr parameter);
    private static long ExStyle(IntPtr window) => Win32SharedNative.GetWindowLongPtrCompat(window, -20);
}
