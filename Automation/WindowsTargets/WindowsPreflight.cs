using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CustomTouchpad;

internal static class WindowsPreflight
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenIntegrityLevel = 25;
    private const int TokenUIAccess = 26;
    private const int ErrorAccessDenied = 5;
    private const int DwmwaCloaked = 14;

    private static readonly Lazy<(uint IntegrityRid, bool UiAccess)> SelfToken = new(ReadSelfToken);

    internal static bool IsBlockedByUipi(uint selfIntegrityRid, bool selfUiAccess, uint targetIntegrityRid, bool targetAccessDenied)
        => !selfUiAccess && (targetAccessDenied || targetIntegrityRid > selfIntegrityRid);

    internal static bool IsPidBlockedByUipi(int targetPid, out string reason)
    {
        reason = "";
        if (targetPid <= 0 || targetPid == Environment.ProcessId) return false;

        var self = SelfToken.Value;
        if (self.UiAccess) return false;

        bool accessDenied = false;
        uint targetIntegrityRid = 0;

        IntPtr hProc = Win32SharedNative.OpenProcess(ProcessQueryLimitedInformation, false, unchecked((uint)targetPid));
        if (hProc == IntPtr.Zero)
        {
            if (Marshal.GetLastWin32Error() == ErrorAccessDenied)
                accessDenied = true;
            else
                return false;
        }
        else
        {
            try
            {
                if (!OpenProcessToken(hProc, TokenQuery, out IntPtr hTok))
                {
                    if (Marshal.GetLastWin32Error() == ErrorAccessDenied)
                        accessDenied = true;
                    else
                        return false;
                }
                else
                {
                    try
                    {
                        targetIntegrityRid = ReadIntegrityRid(hTok);
                    }
                    finally
                    {
                        Win32SharedNative.CloseHandle(hTok);
                    }
                }
            }
            finally
            {
                Win32SharedNative.CloseHandle(hProc);
            }
        }

        if (!IsBlockedByUipi(self.IntegrityRid, self.UiAccess, targetIntegrityRid, accessDenied))
            return false;

        reason = "Target app is running at a higher integrity level (Administrator/UIPI); CustomTouchpad cannot safely access this window. Run CustomTouchpad as Administrator.";
        MacroTrace.Limited("preflight", "blocked-by-uipi", reason, new { targetPid });
        return true;
    }

    internal static uint ReadCloakState(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return 0u;
        return Win32SharedNative.DwmGetWindowAttribute(hwnd, DwmwaCloaked, out uint cloak, sizeof(uint)) == 0 ? cloak : 0u;
    }

    internal static bool IsWindowCloaked(IntPtr hwnd)
        => hwnd != IntPtr.Zero && ReadCloakState(hwnd) != 0;

    internal static string? CloakReason(uint outerCloak, uint hostedCloak)
    {
        if (outerCloak != 0)
            return "Target window is currently hidden or on another virtual desktop (DWM cloaked); action was not sent.";
        if (hostedCloak != 0)
            return "Target UWP/modern app is currently suspended or hidden (CoreWindow cloaked); restore the window first.";
        return null;
    }

    internal static bool CollapsesTreeInBackground(WindowsWindowTarget? target)
    {
        if (target == null) return false;
        if (target.ClassName.Equals("SDL_app", StringComparison.OrdinalIgnoreCase))
            return true;
        string exePath = target.HostedContent?.ExecutablePath ?? target.ExecutablePath;
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            string exeName = Path.GetFileName(exePath);
            if (exeName.Equals("steam.exe", StringComparison.OrdinalIgnoreCase)
                || exeName.Equals("steamwebhelper.exe", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static (uint IntegrityRid, bool UiAccess) ReadSelfToken()
    {
        IntPtr hProc = GetCurrentProcess();
        if (!OpenProcessToken(hProc, TokenQuery, out IntPtr hTok))
            return (0x2000u, false); // Varsayılan Medium Integrity
        try
        {
            uint rid = ReadIntegrityRid(hTok);
            if (rid == 0) rid = 0x2000u;
            bool uiAccess = ReadUiAccess(hTok);
            return (rid, uiAccess);
        }
        finally
        {
            Win32SharedNative.CloseHandle(hTok);
        }
    }

    private static uint ReadIntegrityRid(IntPtr hToken)
    {
        int needed = 0;
        GetTokenInformation(hToken, TokenIntegrityLevel, IntPtr.Zero, 0, out needed);
        if (needed <= 0) return 0u;

        IntPtr buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (!GetTokenInformation(hToken, TokenIntegrityLevel, buffer, needed, out _))
                return 0u;

            IntPtr sid = Marshal.ReadIntPtr(buffer); // TOKEN_MANDATORY_LABEL.Label.Sid
            if (sid == IntPtr.Zero) return 0u;

            IntPtr countPtr = GetSidSubAuthorityCount(sid);
            if (countPtr == IntPtr.Zero) return 0u;

            byte count = Marshal.ReadByte(countPtr);
            if (count == 0) return 0u;

            IntPtr ridPtr = GetSidSubAuthority(sid, (uint)(count - 1));
            return ridPtr == IntPtr.Zero ? 0u : unchecked((uint)Marshal.ReadInt32(ridPtr));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool ReadUiAccess(IntPtr hToken)
    {
        int size = sizeof(int);
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(hToken, TokenUIAccess, buffer, size, out _))
                return false;
            return Marshal.ReadInt32(buffer) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint subAuthorityIndex);
}
