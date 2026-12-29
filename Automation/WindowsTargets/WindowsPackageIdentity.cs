using System.Runtime.InteropServices;
using System.Text;
namespace CustomTouchpad;
internal static class WindowsPackageIdentity
{
    internal const string LegacyMessage = "Bu makro eski sürümde kaydedildi; uygulamayı bir kez açıp makroyu çalıştırın, kimliği kaydedilsin";
    internal static bool Legacy(WindowsWindowTarget target) => target.Aumid == null && Packaged(target);
    internal static bool SameSession(WindowsWindowTarget recorded, WindowsWindowTarget live)
    {
        if (WindowsDraft.SameTarget(recorded, live)) return true;
        if (!Legacy(recorded) || !WindowsScopeRules.SameApplication(recorded, live)
            || recorded.HostedContent is not { } expected || live.HostedContent is not { } content) return false;
        return WindowsDraft.SameTarget(recorded, live with { HostedContent = content with { ApplicationIdentity = expected.ApplicationIdentity } });
    }
    internal static WindowsWindowTarget MigrationTarget(WindowsWindowTarget recorded, IEnumerable<WindowsWindowTarget> observed)
    {
        var candidates = observed.Where(w => WindowsScopeRules.SameApplication(recorded, w)).ToArray();
        var exact = candidates.Where(w => SameSession(recorded, w)).ToArray();
        if (exact.Length == 1) return exact[0];
        if (candidates.Length == 1) return candidates[0];
        throw new WindowsObservationUnknownException("Canlı paket kimliği tekil okunamadı; eski kayıt korundu.");
    }
    internal static WindowsWindowTarget Migrate(WindowsWindowTarget recorded, WindowsWindowTarget live)
        => recorded.Aumid == null && WindowsScopeRules.SameApplication(recorded, live) && Id(live) is { } id
            ? recorded with { Aumid = id } : recorded;
    internal static WindowsWindowTarget Captured(WindowsWindowTarget live)
    {
        if (Valid(live.Aumid) && Valid(live.HostedContent?.ApplicationIdentity) && live.Aumid != live.HostedContent!.ApplicationIdentity)
            throw new WindowsObservationUnknownException("Pencere ve içerik paket kimliği çelişiyor; hedef seçilmedi.");
        return live with { Aumid = Id(live) };
    }
    internal static bool FrameSession(WindowsWindowTarget a, WindowsWindowTarget b)
        => a.Handle == b.Handle && a.ProcessId == b.ProcessId && a.ProcessStartTicks == b.ProcessStartTicks
            && a.ClassName == b.ClassName && a.ExecutablePath.Equals(b.ExecutablePath, StringComparison.OrdinalIgnoreCase);
    internal static bool Present(WindowsWindowTarget recorded, IEnumerable<WindowsWindowTarget> observed)
        => Id(recorded) is { } id && observed.Any(w => Id(w) == id);
    internal static void RequireKnownInventory(WindowsWindowTarget recorded, IEnumerable<WindowsWindowTarget> observed)
    {
        if (Id(recorded) != null && observed.Any(w => Id(w) == null && (WindowsWindowDiscovery.PackageClass(w.ClassName)
            || WindowsSelectorMatching.ClassMatches(recorded.ClassName, w.ClassName))))
            throw new WindowsObservationUnknownException("Olası paket penceresinin AUMID kimliği okunamadı; envanter bilinmiyor, başlatma ve gönderim yapılmadı.");
    }
    // Restore only an identified package frame; the original run owner returns its minimized state.
    internal static WindowsWindowTarget PrepareFrame(WindowsWindowTarget recorded, WindowsWindowTarget frame,
        Action<WindowsWindowTarget, CancellationToken> prepare, Func<WindowsWindowTarget> capture, CancellationToken token)
    {
        if (Id(recorded) == null || Id(recorded) != Id(frame) || frame.ClassName != "ApplicationFrameWindow") return frame;
        token.ThrowIfCancellationRequested();
        prepare(frame, token);
        for (int attempt = 0; ; attempt++) {
            var live = capture();
            token.ThrowIfCancellationRequested();
            if (!FrameSession(frame, live) || Id(frame) != Id(live))
                throw new WindowsObservationUnknownException("Paket frame kimliği geri açılırken değişti; başlatma ve gönderim yapılmadı.");
            if (recorded.HostedContent is not { } expected) return live;
            if (live.HostedContent is { } content) {
                if (content.ApplicationIdentity != Id(recorded) || content.RootClassName != expected.RootClassName
                    || !content.ExecutablePath.Equals(expected.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                    throw new WindowsObservationUnknownException("Geri açılan paketin içerik kimliği değişti; başlatma ve gönderim yapılmadı.");
                return live;
            }
            if (attempt >= 19)
                throw new WindowsObservationUnknownException("Paket frame açık ancak gömülü içerik geri bağlanmadı; başlatma ve gönderim yapılmadı.");
            if (token.WaitHandle.WaitOne(50)) token.ThrowIfCancellationRequested();
        }
    }
    internal static bool Valid(string? id) => id != null && id.Length is > 2 and <= 256 && id.Count(c => c == '!') == 1
        && id[0] != '!' && id[^1] != '!' && !id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '\\' or '/' or '"' or ':');
    internal static string? Id(WindowsWindowTarget target) {
        var content = target.HostedContent?.ApplicationIdentity;
        var id = Valid(content) ? content : target.Aumid;
        return Valid(id) ? id : null;
    }
    internal static bool Packaged(WindowsWindowTarget target) => Id(target) != null || WindowsWindowDiscovery.Hosted(target)
        || target.ClassName.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase)
        || target.FrameworkId.Equals("WinRT", StringComparison.OrdinalIgnoreCase);
    // Shell window identity also works when the hosted CoreWindow is hidden/minimized.
    // PKEY_AppUserModel_ID: Microsoft Learn /windows/win32/properties/props-system-appusermodel-id
    internal static string? WindowAumid(IntPtr window)
    {
        var shell = ReadWindowAumid(window);
        Win32SharedNative.GetWindowThreadProcessId(window, out uint pid);
        var process = ReadProcessAumid(pid);
        MacroTrace.Info("window", "package.aumid", "Paket pencere ve süreç AUMID kaynakları okundu.",
            new { hwnd = window.ToInt64(), pid, shellId = shell.Id, storeHresult = $"0x{shell.StoreHresult:X8}",
                valueHresult = shell.ValueHresult is { } hr ? $"0x{hr:X8}" : null, shell.VariantType, shell.Error,
                processId = process.Id, processCode = process.Code });
        return ConsistentAumid(shell.Id, process.Id);
    }
    internal static string? ConsistentAumid(string? windowId, string? processId)
    {
        if (Valid(windowId) && Valid(processId) && windowId != processId)
            throw new WindowsObservationUnknownException("Pencere ve süreç AUMID kimlikleri çelişiyor; envanter bilinmiyor, başlatma ve gönderim yapılmadı.");
        return Valid(windowId) ? windowId : Valid(processId) ? processId : null;
    }
    private sealed record ShellIdentity(string? Id, int StoreHresult, int? ValueHresult, ushort VariantType, string Error);
    private static ShellIdentity ReadWindowAumid(IntPtr window)
    {
        IPropertyStore? store = null; var value = new Variant(); int storeHr = 0; int? valueHr = null;
        try {
            var iid = typeof(IPropertyStore).GUID;
            storeHr = SHGetPropertyStoreForWindow(window, ref iid, out store);
            if (storeHr != 0 || store == null) return new(null, storeHr, null, 0, "Property store okunamadı.");
            var key = new PropertyKey { Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
            valueHr = store.GetValue(ref key, out value);
            string? id = valueHr == 0 && value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null;
            return new(Valid(id) ? id : null, storeHr, valueHr, value.Type, Valid(id) ? "" : "AUMID değeri boş veya geçersiz.");
        }
        catch (Exception ex) { return new(null, storeHr, valueHr, value.Type, $"0x{ex.HResult:X8}: {ex.Message}"); }
        finally { PropVariantClear(ref value); if (store != null) Marshal.ReleaseComObject(store); }
    }
    private static (string? Id, int Code) ReadProcessAumid(uint pid)
    {
        IntPtr process = Win32SharedNative.OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == IntPtr.Zero) return (null, Marshal.GetLastWin32Error());
        try {
            uint length = 0;
            int code = GetApplicationUserModelId(process, ref length, null);
            if (code != 122 || length is 0 or > 2048) return (null, code);
            var buffer = new StringBuilder((int)length);
            code = GetApplicationUserModelId(process, ref length, buffer);
            string id = buffer.ToString();
            return (code == 0 && Valid(id) ? id : null, code);
        }
        finally { Win32SharedNative.CloseHandle(process); }
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder? id);
    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct Variant {
        [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Pointer;
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out Variant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref Variant value);
        [PreserveSig] int Commit();
    }
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid iid, out IPropertyStore? store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Variant value);
}
