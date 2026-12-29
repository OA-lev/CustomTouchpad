#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CustomTouchpad;

public sealed record GameGuardDecision(bool Blocked, string Reason);

public static class GameGuard
{
    private static readonly string[] GameLibraryPaths = new[]
    {
        @"\steamapps\common\",
        @"\Epic Games\",
        @"\Riot Games\",
        @"\EA Games\",
        @"\Ubisoft Game Launcher\games\",
        @"\XboxGames\",
        @"\GOG Galaxy\Games\",
        @"\Battle.net\",
        @"\Rockstar Games\"
    };

    private static readonly HashSet<string> NonGameBrowsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome",
        "msedge",
        "firefox",
        "brave",
        "opera",
        "vivaldi",
        "zen",
        "waterfox"
    };

    private static readonly HashSet<string> AntiCheatProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "vgc",
        "EasyAntiCheat",
        "EasyAntiCheat_EOS",
        "EasyAntiCheat_EOS_Setup",
        "BEService",
        "BEService_x64",
        "FACEIT",
        "FACEITService",
        "faceitclient",
        "PnkBstrA",
        "PnkBstrB",
        "GameMon",
        "GameMon64",
        "xhunter1",
        "mhyprot2",
        "ACE-Service",
        "EOSOverlayRenderer-Win64-Shipping"
    };

    private static readonly object CacheLock = new();
    private static long _lastScanTick;
    private static bool _hasScanResult;
    private static bool _cachedAntiCheatRunning;
    private const long CacheDurationMs = 5000;

    public static GameGuardDecision Evaluate(bool d3dFullScreen, bool coversMonitor, bool antiCheatRunning, string? executablePath)
    {
        if (d3dFullScreen)
            return new GameGuardDecision(true, "Fullscreen game/app detected");
        if (coversMonitor && antiCheatRunning && !IsNonGameBrowser(executablePath))
            return new GameGuardDecision(true, "Fullscreen window while anti-cheat is running");
        if (coversMonitor && IsGameLibraryPath(executablePath))
            return new GameGuardDecision(true, "Fullscreen app in game library folder");
        return new GameGuardDecision(false, "");
    }

    public static bool IsNonGameBrowser(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(path);
            return name.Length > 0 && NonGameBrowsers.Contains(name);
        }
        catch { return false; }
    }

    public static bool IsGameLibraryPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string normalized = path.IndexOf('/') >= 0 ? path.Replace('/', '\\') : path;
        for (int i = 0; i < GameLibraryPaths.Length; i++)
        {
            if (normalized.Contains(GameLibraryPaths[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool AntiCheatRunning()
    {
        lock (CacheLock)
        {
            long now = Environment.TickCount64;
            if (_hasScanResult && (now - _lastScanTick) >= 0 && (now - _lastScanTick) < CacheDurationMs)
                return _cachedAntiCheatRunning;

            _cachedAntiCheatRunning = ScanProcesses();
            _lastScanTick = now;
            _hasScanResult = true;
            return _cachedAntiCheatRunning;
        }
    }

    private static bool ScanProcesses()
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("guard", "game-guard.processes-error", "Could not read anti-cheat process list.", error: ex);
            return false;
        }

        bool found = false;
        foreach (var p in processes)
        {
            using (p)
            {
                if (found) continue;
                try
                {
                    if (AntiCheatProcesses.Contains(p.ProcessName))
                        found = true;
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Limited("guard", "game-guard.process-name-error", "Could not read process name.", error: ex);
                }
            }
        }
        return found;
    }

    public static GameGuardDecision Check(TriggerContext context)
    {
        return CheckWindow(context?.Window ?? 0, context?.ExecutablePath);
    }

    public static GameGuardDecision CheckWindow(long windowHandle, string? executablePath = null)
    {
        bool d3d = false;
        try
        {
            if (SHQueryUserNotificationState(out int state) == 0 && state == 3)
                d3d = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("guard", "game-guard.notification-state-error", "SHQueryUserNotificationState call failed.", error: ex);
            d3d = false;
        }

        bool coversMonitor = CheckCoversMonitor(windowHandle);
        if (coversMonitor && string.IsNullOrEmpty(executablePath) && windowHandle != 0)
        {
            try
            {
                _ = Win32SharedNative.GetWindowThreadProcessId((IntPtr)windowHandle, out uint pid);
                if (pid != 0)
                {
                    using var p = Process.GetProcessById((int)pid);
                    executablePath = p.MainModule?.FileName;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MacroTrace.Limited("guard", "game-guard.exe-error", "Could not read window executable path.", error: ex);
            }
        }

        return Evaluate(d3d, coversMonitor, coversMonitor && AntiCheatRunning(), executablePath);
    }

    private static bool CheckCoversMonitor(long windowHandle)
    {
        if (windowHandle == 0) return false;
        IntPtr hwnd = (IntPtr)windowHandle;
        try
        {
            var sb = new StringBuilder(256);
            if (Win32SharedNative.GetClassName(hwnd, sb, sb.Capacity) > 0)
            {
                string cls = sb.ToString();
                if (string.Equals(cls, "Progman", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cls, "WorkerW", StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            if (!Win32SharedNative.GetWindowRect(hwnd, out Win32SharedNative.RectNative winRect))
                return false;

            IntPtr hMonitor = Win32SharedNative.MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (hMonitor == IntPtr.Zero)
                return false;

            var mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf<MONITORINFO>();
            if (!GetMonitorInfo(hMonitor, ref mi))
                return false;

            return winRect.Left <= mi.rcMonitor.Left &&
                   winRect.Top <= mi.rcMonitor.Top &&
                   winRect.Right >= mi.rcMonitor.Right &&
                   winRect.Bottom >= mi.rcMonitor.Bottom;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("guard", "game-guard.monitor-bounds-error", "Window fullscreen measurement failed.", error: ex);
            return false;
        }
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public Win32SharedNative.RectNative rcMonitor;
        public Win32SharedNative.RectNative rcWork;
        public uint dwFlags;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHQueryUserNotificationState(out int pquns);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}
