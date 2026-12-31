using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CustomTouchpad;

// Read once, synchronously, before any profile I/O or await. No activation, UIA calls or process enumeration.
internal static class ForegroundContextReader
{
    public static TriggerContext Capture()
    {
        IntPtr window = Win32SharedNative.GetForegroundWindow();
        var snapshot = ForWindow(window);
        return Win32SharedNative.GetForegroundWindow() == window ? snapshot : TriggerContext.Unknown("Okuma sırasında ön plan değişti.");
    }
    internal static TriggerContext ForWindow(IntPtr window)
    {
        try {
            if (window == IntPtr.Zero || !IsWindow(window)) return TriggerContext.Unknown("Ön plan penceresi yok.");
            GetWindowThreadProcessId(window, out uint pid);
            if (pid == 0) return TriggerContext.Unknown("Ön plan süreci okunamadı.");
            using var process = Process.GetProcessById(checked((int)pid));
            long start = process.StartTime.ToUniversalTime().Ticks;
            string exe = "";
            try { exe = process.MainModule?.FileName ?? ""; } catch (System.ComponentModel.Win32Exception) { }
            var (aumid, state) = ReadAumid(pid);
            // ApplicationFrameHost is not the packaged application's identity. A single proven child root
            // is required; any unreadable candidate prevents false uniqueness (same contract as hosted UIA scope).
            if (System.IO.Path.GetFileName(exe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase); bool unknown = false; int seen = 0;
                EnumChildWindows(window, (child, _) => {
                    if (++seen > 4096) { unknown = true; return false; }
                    var cls = new StringBuilder(256); GetClassName(child, cls, cls.Capacity);
                    if (cls.ToString() != "Windows.UI.Core.CoreWindow") return true;
                    if (Win32SharedNative.GetAncestor(child, 2) != Win32SharedNative.GetAncestor(window, 2)) { unknown = true; return true; }
                    GetWindowThreadProcessId(child, out uint childPid);
                    if (childPid == pid || childPid == 0) { unknown = true; return true; }
                    var read = ReadAumid(childPid);
                    if (read.State != IdentityReadState.Known) unknown = true; else identities.Add(read.Value);
                    return true;
                }, IntPtr.Zero);
                (aumid, state) = HostedIdentity(identities, unknown, () => WindowsPackageIdentity.WindowAumid(window));
                // A host exe path cannot act as a classic application's identity.
                exe = "";
            }
            GetWindowThreadProcessId(window, out uint after);
            if (!IsWindow(window) || after != pid || process.HasExited || process.StartTime.ToUniversalTime().Ticks != start)
                return TriggerContext.Unknown("Ön plan pencere/süreç kimliği okuma sırasında değişti.");
            return new(window.ToInt64(), (int)pid, start, exe, aumid,
                System.IO.Path.IsPathFullyQualified(exe) ? IdentityReadState.Known : IdentityReadState.Unknown, state,
                state == IdentityReadState.Unknown ? "Paket uygulama kimliği okunamadı." : "");
        }
        catch (Exception ex) { return TriggerContext.Unknown("Ön plan kimliği doğrulanamadı: " + ex.Message); }
    }
    internal static (string Value, IdentityReadState State) HostedIdentity(IReadOnlyCollection<string> identities, bool unknown, Func<string?> fallback)
    {
        if (identities.Count == 0 && fallback() is { } id && WindowsPackageIdentity.Valid(id)) return (id, IdentityReadState.Known);
        return !unknown && identities.Count == 1 ? (identities.Single(), IdentityReadState.Known) : ("", IdentityReadState.Unknown);
    }
    internal static ApplicationIdentity? Application(TriggerContext context) => context.AumidState == IdentityReadState.Known
        ? new(ApplicationIdentityKind.Aumid, context.Aumid)
        : context.AumidState == IdentityReadState.Absent && context.ExecutableState == IdentityReadState.Known
            ? new(ApplicationIdentityKind.ExecutablePath, context.ExecutablePath) : null;
    private static (string Value, IdentityReadState State) ReadAumid(uint pid)
    {
        IntPtr process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == IntPtr.Zero) return ("", IdentityReadState.Unknown);
        try {
            int length = 2048; var value = new StringBuilder(length);
            int result = GetApplicationUserModelId(process, ref length, value);
            return result == 0 && value.Length > 0 ? (value.ToString(), IdentityReadState.Known)
                : result == 15703 ? ("", IdentityReadState.Absent) : ("", IdentityReadState.Unknown); // APPMODEL_ERROR_NO_APPLICATION
        }
        finally { CloseHandle(process); }
    }
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window, WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int length);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);
}
