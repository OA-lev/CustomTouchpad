using System.Diagnostics;
using System.ComponentModel;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Text.Json;

namespace CustomTouchpad;

internal sealed record TestHookRequest(string Cmd, string[] Args);
internal sealed record TestHookResponse(bool Ok, string Message, object Data)
{
    internal static TestHookResponse Success(string message, object? data = null) => new(true, message, data ?? new { });
    internal static TestHookResponse Error(string message) => new(false, message, new { });
}

internal static class TestHookProtocol
{
    internal const int MaxLine = 65536;
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    internal static string PipeName => "CustomTouchpad.TestHook." + Process.GetCurrentProcess().SessionId;
    internal static readonly IReadOnlyDictionary<string, (int Min, int Max)> Commands = new Dictionary<string, (int, int)>(StringComparer.Ordinal) {
        ["ping"] = (0, 0), ["mode"] = (1, 1), ["trigger"] = (1, 1), ["trigger-region"] = (2, 2),
        ["wait-idle"] = (0, 1), ["last-run"] = (0, 0), ["questions"] = (0, 0), ["answer"] = (1, 1),
        ["pick-window"] = (1, 1), ["record"] = (1, 1), ["setup-test-gesture"] = (1, 1), ["bind"] = (2, 2),
        ["set-scope"] = (2, 2), ["macros"] = (0, 0), ["mark"] = (1, 1), ["shutdown"] = (0, 0),
        ["inject-touch-seq"] = (1, 1), ["rail-control"] = (1, 2), ["trigger-emergency"] = (0, 0),
        ["set-setting"] = (2, 2), ["input-state"] = (0, 0)
    };
    internal static TestHookRequest Parse(string line)
    {
        if (line.Length > MaxLine) throw new InvalidDataException("Komut satırı 64 KiB sınırını aşıyor.");
        var request = JsonSerializer.Deserialize<TestHookRequest>(line, Json) ?? throw new InvalidDataException("JSON komutu boş.");
        if (request.Cmd == null || !Commands.TryGetValue(request.Cmd, out var count)) throw new InvalidDataException("Bilinmeyen komut.");
        if (request.Args == null || request.Args.Length < count.Min || request.Args.Length > count.Max
            || request.Args.Any(a => string.IsNullOrWhiteSpace(a) || a.Contains('\0')))
            throw new InvalidDataException("Komut bağımsız değişkenleri eksik veya geçersiz: " + request.Cmd);
        return request;
    }
    internal static async Task<string> ReadLineAsync(StreamReader reader, CancellationToken token, int limit = MaxLine)
    {
        var line = new StringBuilder(); var buffer = new char[1];
        while (await reader.ReadAsync(buffer.AsMemory(), token) != 0) {
            if (buffer[0] == '\n') return line.ToString().TrimEnd('\r');
            if (line.Length >= limit) throw new InvalidDataException("Komut satırı 64 KiB sınırını aşıyor.");
            line.Append(buffer[0]);
        }
        throw new EndOfStreamException("JSON satırı tamamlanmadan kanal kapandı.");
    }
    internal static PipeSecurity Security()
    {
        var sid = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Geçerli kullanıcı kimliği okunamadı.");
        var security = new PipeSecurity(); security.SetAccessRuleProtection(true, false); security.SetOwner(sid);
        security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }
    internal static bool ValidateStartup(string[] args, out string? settings, out string error)
    {
        settings = null; error = "";
        try {
            if (args.Count(a => a == "--settings") != 1) throw new InvalidDataException("--test-hook için açık --settings <yalıtılmış-yol> zorunludur.");
            int index = Array.IndexOf(args, "--settings");
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--")) throw new InvalidDataException("--settings yolu eksik.");
            settings = IsolatedPath(args[index + 1]); return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }
    // Reject redirected paths as well as lexical aliases, before loading any settings.
    internal static string IsolatedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\") || path.Contains('~')) throw new InvalidDataException("Yerel ve açık bir yalıtılmış ayar yolu kullanın.");
        string full = Path.GetFullPath(path);
        if (full[2..].Contains(':') || full.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(p => p.EndsWith(' ') || p.EndsWith('.')))
            throw new InvalidDataException("Ayar yolu takma ad veya alternatif veri akışı içeremez.");
        string realDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CustomTouchpad");
        if (full.Equals(realDirectory, StringComparison.OrdinalIgnoreCase) || full.StartsWith(realDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("TEST KANCASI gerçek CustomTouchpad profilinde açılamaz; yalıtılmış --settings kullanın.");
        for (string? current = full; current != null; current = Path.GetDirectoryName(current)) {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Yalıtılmış ayar yolunda bağlantı veya yönlendirme kullanılamaz.");
        }
        string? directory = Path.GetDirectoryName(full);
        if (directory != null && Directory.Exists(directory)) {
            foreach (string sibling in Directory.EnumerateFileSystemEntries(directory, Path.GetFileName(full) + "*")) {
                CheckFileIsolation(sibling, profileDirectory: directory);
            }
        }
        return full;
    }
    internal readonly record struct IsolationFileInformation(uint Links, FileAttributes Attributes, uint Volume = 0, ulong FileId = 0);
    internal sealed class IsolationReadException(string operation, int code) : Win32Exception(code)
    {
        internal string Operation { get; } = operation;
    }
    // Metadata access (desiredAccess=0) also inspects our exclusively held .lock files;
    // no sibling, including a lock file, is exempt from redirection/hardlink checks.
    internal static IsolationFileInformation ReadIsolationInformation(string path)
    {
        using var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, 3,
            0x00200000 | 0x02000000, IntPtr.Zero); // OPEN_REPARSE_POINT | BACKUP_SEMANTICS
        if (handle.IsInvalid) throw new IsolationReadException("CreateFileW", Marshal.GetLastWin32Error());
        if (!GetFileInformationByHandle(handle, out var information))
            throw new IsolationReadException("GetFileInformationByHandle", Marshal.GetLastWin32Error());
        return new(information.NumberOfLinks, (FileAttributes)information.Attributes, information.VolumeSerial,
            ((ulong)information.IndexHigh << 32) | information.IndexLow);
    }
    // Win32 returns volume-relative names. Resolve them against the file's mount point,
    // not the process's current drive; never silently accept a truncated enumeration.
    internal static IReadOnlyList<string> ReadLinkNames(string path)
    {
        string full = Path.GetFullPath(path);
        var volume = new StringBuilder(32768);
        if (!GetVolumePathName(full, volume, (uint)volume.Capacity))
            throw new IsolationReadException("GetVolumePathNameW", Marshal.GetLastWin32Error());
        uint length = 32768;
        var name = new StringBuilder((int)length);
        IntPtr find = FindFirstFileName(full, 0, ref length, name);
        if (find == new IntPtr(-1)) throw new IsolationReadException("FindFirstFileNameW", Marshal.GetLastWin32Error());
        var names = new List<string>();
        try {
            while (true) {
                string relative = name.ToString();
                if (!relative.StartsWith('\\') || relative.StartsWith(@"\\") || relative.Contains(':'))
                    throw new InvalidDataException("Bağlantı adı birim göreli biçimde değil.");
                names.Add(Path.GetFullPath(Path.Combine(volume.ToString(), relative.TrimStart('\\'))));
                if (names.Count > 65536) throw new InvalidDataException("Bağlantı adı listesi sınırı aşıldı.");
                length = (uint)name.Capacity;
                if (FindNextFileName(find, ref length, name)) continue;
                int error = Marshal.GetLastWin32Error();
                if (error == 38) break; // ERROR_HANDLE_EOF, the only successful end of enumeration.
                if (error == 234 && length is > 0 and <= 1048576) {
                    name = new StringBuilder((int)length);
                    if (FindNextFileName(find, ref length, name)) continue;
                    error = Marshal.GetLastWin32Error();
                }
                throw new IsolationReadException("FindNextFileNameW", error);
            }
        }
        finally { FindClose(find); }
        return names;
    }
    // The build source identifies this project's root; an arbitrary working directory cannot widen it.
    private static string SourceProjectRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", ".."));
    internal static bool AllowedLinks(string path, string directory, uint expected, IReadOnlyList<string> names,
        string realDirectory, string projectRoot, out bool driveLinks)
    {
        driveLinks = false;
        string real = Path.TrimEndingDirectorySeparator(Path.GetFullPath(realDirectory));
        string isolated = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string project = Path.GetFullPath(projectRoot);
        bool Inside(string name, string root) => name.Equals(root, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        var all = names.Select(n => Path.IsPathFullyQualified(n) ? Path.GetFullPath(n) : "").ToArray();
        if (all.Any(string.IsNullOrEmpty) || all.Length != expected || all.Distinct(StringComparer.OrdinalIgnoreCase).Count() != expected
            || !all.Contains(Path.GetFullPath(path), StringComparer.OrdinalIgnoreCase)) return false;
        // Reject real-profile aliases lexically, before any filesystem read of those names.
        if (all.Any(n => Inside(n, real))) return false;
        foreach (string name in all) {
            if (!Inside(name, isolated)) {
                bool drive = Path.GetPathRoot(name)!.Equals(Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase)
                    && new[] { ".tmp.driveupload", ".tmp.drivedownload" }.Any(d =>
                        name.StartsWith(Path.Combine(project, d) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                if (!drive) return false;
                driveLinks = true;
            }
            // Check every ancestor, including the trusted root, for redirection.
            for (string? current = name; current != null; current = Path.GetDirectoryName(current))
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return false;
        }
        return true;
    }
    internal static void CheckFileIsolation(string path, Func<string, IsolationFileInformation>? read = null, Action<int>? delay = null,
        Func<string, IReadOnlyList<string>>? linkNames = null, string? profileDirectory = null,
        string? realDirectory = null, string? projectRoot = null)
    {
        read ??= ReadIsolationInformation; delay ??= Thread.Sleep; linkNames ??= ReadLinkNames;
        profileDirectory ??= Path.GetDirectoryName(Path.GetFullPath(path))!;
        realDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CustomTouchpad");
        projectRoot ??= SourceProjectRoot();
        int retries = 0, sharingRetries = 0;
        for (int attempt = 0; ; attempt++) {
            IsolationFileInformation information;
            try { information = read(path); }
            catch (Win32Exception ex) {
                string operation = ex is IsolationReadException failure ? failure.Operation : "dosya meta veri okuması";
                if (ex.NativeErrorCode == 32 && sharingRetries < 3 && retries < 10) {
                    sharingRetries++; retries++;
                    MacroTrace.Info("testhook", "isolation.retry", "Ayar ailesi paylaşım ihlali yeniden denenecek.",
                        new { path, operation, win32 = ex.NativeErrorCode, attempt = attempt + 1, delayMs = 50 });
                    delay(50); continue;
                }
                string message = $"Ayar ailesindeki '{path}' dosyasının yalıtımı okunamadı: {operation}, Win32 hata kodu {ex.NativeErrorCode} ({ex.Message}).";
                MacroTrace.Warn("testhook", "isolation.failed", message,
                    new { path, operation, win32 = ex.NativeErrorCode, attempts = attempt + 1 });
                throw new InvalidDataException(message, ex);
            }
            if ((information.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0 && information.Links > 1) {
                IReadOnlyList<string> names = Array.Empty<string>(); string? nameError = null;
                bool internalLinks = false, allowedLinks = false, driveLinks = false;
                try {
                    names = linkNames(path);
                    allowedLinks = AllowedLinks(path, profileDirectory, information.Links, names, realDirectory, projectRoot, out driveLinks);
                    internalLinks = allowedLinks && !driveLinks;
                    // A changing link count is not proof of a complete, isolated list.
                    if (allowedLinks) { allowedLinks = read(path) == information; internalLinks &= allowedLinks; }
                }
                catch (Exception ex) when (ex is Win32Exception or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { allowedLinks = internalLinks = false; nameError = ex.Message; }
                MacroTrace.Write("testhook", "isolation.links", allowedLinks ? TraceLevel.Info : TraceLevel.Warn,
                    allowedLinks ? driveLinks ? "dış geçici bağlantı (Drive): bütün adların yalıtımı doğrulandı."
                        : "İç bağlantı: tüm sabit bağlantılar yalıtılmış profil klasöründe." : "Sabit bağlantı adları yalıtımı doğrulamadı.",
                    new { path, links = information.Links, names, internalLinks, allowedLinks, driveLinks, error = nameError });
                if (allowedLinks) return;
            }
            // Retain the old bounded grace period for changing or unreadable links.
            // Acceptance depends on a complete allowed-name proof, never a delay.
            if ((information.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0
                && information.Links > 1 && retries < 10) {
                retries++;
                MacroTrace.Info("testhook", "isolation.retry", "Ayar ailesi geçici sabit bağlantısı yeniden denenecek.",
                    new { path, links = information.Links, attempt = attempt + 1, delayMs = 50 });
                delay(50); continue;
            }
            string? error = (information.Attributes & FileAttributes.ReparsePoint) != 0 ? "yönlendirme içeriyor"
                : (information.Attributes & FileAttributes.Directory) != 0 ? null
                : information.Links > 1 ? $"sabit bağlantı içeriyor (bağlantı sayısı {information.Links})"
                : information.Links == 0 ? "bağlantı sayısı okunamadı (0)" : null;
            if (error != null) {
                string message = $"Ayar ailesindeki '{path}' dosyası {error}; yalıtım doğrulanamadı.";
                MacroTrace.Warn("testhook", "isolation.refused", message, new { path, links = information.Links, attributes = information.Attributes.ToString() });
                throw new InvalidDataException(message);
            }
            return;
        }
    }
    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileName(string path, uint flags, ref uint length, StringBuilder name);
    [DllImport("kernel32.dll", EntryPoint = "FindNextFileNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool FindNextFileName(IntPtr find, ref uint length, StringBuilder name);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr find);
    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetVolumePathName(string path, StringBuilder volume, uint length);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [StructLayout(LayoutKind.Sequential)] private struct FileInformation
    {
        internal uint Attributes; internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        internal uint VolumeSerial, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    internal static async Task<int> SendAsync(string[] args, string? pipeName = null)
    {
        TestHookResponse response;
        try { Parse(JsonSerializer.Serialize(new TestHookRequest(args.FirstOrDefault()!, args.Skip(1).ToArray()), Json)); }
        catch (Exception ex) { Console.WriteLine(JsonSerializer.Serialize(TestHookResponse.Error(ex.Message), Json)); return 1; }
        try {
            using var timeout = new CancellationTokenSource(60000);
            using var pipe = new NamedPipeClientStream(".", pipeName ?? PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try { await pipe.ConnectAsync(1500, timeout.Token); }
            catch (Exception ex) when (ex is TimeoutException or IOException) {
                Console.WriteLine(JsonSerializer.Serialize(TestHookResponse.Error("Test kanalı yok veya erişilemiyor."), Json)); return 3;
            }
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, new UTF8Encoding(false, true), false, 4096, true);
            await writer.WriteLineAsync(JsonSerializer.Serialize(new TestHookRequest(args[0], args.Skip(1).ToArray()), Json).AsMemory(), timeout.Token);
            string line = await ReadLineAsync(reader, timeout.Token, 1_000_000);
            response = JsonSerializer.Deserialize<TestHookResponse>(line, Json) ?? throw new InvalidDataException("Kanal cevabı boş.");
        }
        catch (Exception ex) { response = TestHookResponse.Error(ex is OperationCanceledException ? "Komut 60 saniyede tamamlanmadı; last-run ile kontrol edin." : "Kanal işlemi tamamlanamadı."); }
        Console.WriteLine(JsonSerializer.Serialize(response, Json)); return response.Ok ? 0 : 1;
    }
}

internal sealed class TestHookServer : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<TestHookRequest, CancellationToken, Task<TestHookResponse>> _dispatch;
    private readonly Action _shutdown;
    private readonly string _name;
    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal TestHookServer(Func<TestHookRequest, CancellationToken, Task<TestHookResponse>> dispatch, Action shutdown, string? name = null)
        { _dispatch = dispatch; _shutdown = shutdown; _name = name ?? TestHookProtocol.PipeName; }
    internal void Start()
    {
        // Acquire the first instance synchronously: a collision must fail startup, never silently attach.
        var first = Open(); Completion = Task.Run(() => LoopAsync(first));
    }
    private NamedPipeServerStream Open() => NamedPipeServerStreamAcl.Create(_name, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, 4096, TestHookProtocol.Security());
    private async Task LoopAsync(NamedPipeServerStream first)
    {
        NamedPipeServerStream? next = first;
        try {
            while (!_stop.IsCancellationRequested) {
                using var pipe = next ?? Open(); next = null;
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); timeout.CancelAfter(60000);
                using var reader = new StreamReader(pipe, new UTF8Encoding(false, true), false, 4096, true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
                TestHookResponse response; TestHookRequest? request = null;
                try {
                    request = TestHookProtocol.Parse(await TestHookProtocol.ReadLineAsync(reader, timeout.Token));
                    MacroTrace.Info("testhook", "command", "Test komutu alındı.", new { command = request.Cmd });
                    response = await _dispatch(request, timeout.Token).WaitAsync(timeout.Token);
                }
                catch (Exception ex) { response = TestHookResponse.Error(ex is OperationCanceledException ? "Komut süresi doldu; işlem durumunu kontrol edin." : MacroTrace.Safe(ex.Message)); }
                MacroTrace.Info("testhook", "result", "Test komutu tamamlandı.", new { command = request?.Cmd ?? "invalid", ok = response.Ok, message = MacroTrace.Safe(response.Message) });
                try { await writer.WriteLineAsync(JsonSerializer.Serialize(response, TestHookProtocol.Json).AsMemory(), timeout.Token); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                if (request?.Cmd == "shutdown" && response.Ok) { _shutdown(); return; }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) { MacroTrace.Error("testhook", "channel.failed", "Test kanalı kapandı.", error: ex); }
        finally { next?.Dispose(); }
    }
    public void Dispose() { _stop.Cancel(); }
}
