using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text;

namespace CustomTouchpad.Electron;

public sealed class BrowserSession : IAsyncDisposable
{
    internal CdpConnection Cdp { get; } = new();
    public BrowserIdentity Identity { get; private set; } = null!;
    public Uri Endpoint { get; private set; } = null!;
    public string? OwnedProfile { get; private set; }
    public bool RetainTemporaryProfile { get; private set; }
    public string CleanupNotice { get; private set; } = "";
    private int _disposed;
    private string? _ownedProfileRoot;
    private Process? _owned;
    private ProcessIdentity? _expected;
    private readonly StringBuilder _diagnostics = new();

    public static ProcessIdentity ReadProcessIdentity(int pid)
    {
        using var process = Process.GetProcessById(pid);
        if (process.HasExited) throw new MotorException("Hedef süreç kapandı.");
        return new(pid, process.StartTime.ToUniversalTime().Ticks,
            Path.GetFullPath(process.MainModule?.FileName ?? throw new MotorException("Hedef exe yolu okunamadı.")));
    }

    public static string OriginOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) throw new MotorException("Sayfa adresi geçersiz.");
        // Opaque documents (file:, data:) are identified by their URL without the fragment: hash routing inside
        // the same document (AnythingLLM's file:// SPA) is not a navigation; a real one also changes the loaderId.
        return uri.Scheme is "http" or "https" ? uri.GetLeftPart(UriPartial.Authority) : "opaque:" + url.Split('#')[0];
    }

    // No scanning, injection, port enabling or process termination in attach mode.
    public static async Task<BrowserSession> AttachAsync(Uri endpoint, ProcessIdentity expected,
        bool explicitUserConsent, CancellationToken token = default)
    {
        MacroTrace.Info("cdp", "attach.begin", "Mevcut Electron oturumuna bağlantı istendi.", new { pid = expected.ProcessId, exe = expected.ExecutablePath, url = MacroTrace.CleanUrl(endpoint.ToString()), explicitUserConsent });
        if (!explicitUserConsent) throw new MotorException("Mevcut CDP hedefine bağlanmak için açık kullanıcı izni gerekir.");
        CdpConnection.ValidateLoopback(endpoint, "http");
        var session = new BrowserSession { Endpoint = endpoint, _expected = expected };
        try { await session.ConnectAsync(token); return session; }
        catch (Exception ex) { MacroTrace.Warn("cdp", "connect.fail", "Electron oturumu bağlanamadı.", error: ex); await session.DisposeAsync(); throw; }
    }

    // The browser itself asks the OS for an unused port (port 0); no scan or reservation race.
    public static async Task<BrowserSession> LaunchHeadlessAsync(string executable, string profileRoot,
        Uri initialUrl, CancellationToken token = default)
        => await LaunchCoreAsync(executable, profileRoot, initialUrl, false, token);

    internal static Task<BrowserSession> LaunchFixtureHeadlessAsync(string executable, string profileRoot, Uri initialUrl, CancellationToken token = default)
        => LaunchCoreAsync(executable, profileRoot, initialUrl, true, token);

    // Explicit opt-in by a caller; uses a new profile, never an existing application's profile.
    public static Task<BrowserSession> LaunchApplicationAsync(string executable, string temporaryProfileRoot, CancellationToken token = default,
        bool retainTemporaryProfile = false, IReadOnlyDictionary<string, string>? environment = null)
        => LaunchCoreAsync(executable, temporaryProfileRoot, new Uri("about:blank"), false, token, application: true, retainTemporaryProfile, environment);

    private static async Task<BrowserSession> LaunchCoreAsync(string executable, string profileRoot,
        Uri initialUrl, bool fixtureSandboxWorkaround, CancellationToken token, bool application = false,
        bool retainTemporaryProfile = false, IReadOnlyDictionary<string, string>? environment = null)
    {
        if (!File.Exists(executable)) throw new MotorException("Chromium çalıştırılabilir dosyası bulunamadı.");
        string profile = Path.Combine(Path.GetFullPath(profileRoot), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var session = new BrowserSession { OwnedProfile = profile, RetainTemporaryProfile = retainTemporaryProfile,
            _ownedProfileRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileRoot)) };
        try
        {
            var start = new ProcessStartInfo(Path.GetFullPath(executable)) {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!,
                RedirectStandardError = true, RedirectStandardOutput = true
            };
            if (environment != null) foreach (var (key, value) in environment) start.Environment[key] = value;
            foreach (var arg in new[] { "--remote-debugging-address=127.0.0.1", "--remote-debugging-port=0",
                "--user-data-dir=" + profile, "--no-first-run", "--no-default-browser-check" }) start.ArgumentList.Add(arg);
            if (!application) foreach (var arg in new[] { "--headless=new", "--disable-extensions", "--disable-background-networking",
                "--disable-component-update", "--disable-sync", "--disable-gpu", "--in-process-gpu", "--window-size=1200,900", initialUrl.AbsoluteUri }) start.ArgumentList.Add(arg);
            // Restricted-runner workaround is limited to our loopback fixture launch.
            // The public launcher retains Chromium's default sandbox and process model.
            if (fixtureSandboxWorkaround)
            {
                CdpConnection.ValidateLoopback(initialUrl, "http");
                start.ArgumentList.Add("--no-sandbox");
                start.ArgumentList.Add("--no-proxy-server");
            }
            session._owned = Process.Start(start) ?? throw new MotorException("Headless Chromium başlatılamadı.");
            session._owned.ErrorDataReceived += (_, e) => { lock(session._diagnostics) { if (session._diagnostics.Length < 65536) session._diagnostics.AppendLine(e.Data); } };
            session._owned.OutputDataReceived += (_, e) => { lock(session._diagnostics) { if (session._diagnostics.Length < 65536) session._diagnostics.AppendLine(e.Data); } };
            session._owned.BeginErrorReadLine(); session._owned.BeginOutputReadLine();
            session._expected = ReadProcessIdentity(session._owned.Id);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(application ? 60_000 : 15_000);
            string portFile = Path.Combine(profile, "DevToolsActivePort");
            while (true)
            {
                limit.Token.ThrowIfCancellationRequested();
                if (session._owned.HasExited) throw new MotorException($"Başlatılan {(application ? "uygulama" : "headless süreç")} erken kapandı; çıkış kodu: {session._owned.ExitCode}. Profil: {profile}");
                if (File.Exists(portFile))
                {
                    var lines = await File.ReadAllLinesAsync(portFile, limit.Token);
                    if (lines.Length >= 2 && int.TryParse(lines[0], out int port) && port is > 0 and <= 65535)
                    { session.Endpoint = new Uri($"http://127.0.0.1:{port}"); break; }
                }
                await Task.Delay(50, limit.Token);
            }
            await session.ConnectAsync(limit.Token);
            return session;
        }
        catch (Exception ex) { MacroTrace.Warn("cdp", "connect.fail", "Electron oturumu bağlanamadı.", error: ex); await session.DisposeAsync(); throw; }
    }

    private async Task ConnectAsync(CancellationToken token)
    {
        CdpConnection.ValidateLoopback(Endpoint, "http");
        ValidateOsIdentity();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(10_000);
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        using var http = new HttpClient(handler) { MaxResponseContentBufferSize = CdpConnection.MaxMessageBytes };
        using var response = await http.GetAsync(new Uri(Endpoint, "/json/version"), timeout.Token);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
        if (bytes.Length > CdpConnection.MaxMessageBytes) throw new MotorException("CDP keşif yanıtı çok büyük.");
        using var version = JsonDocument.Parse(bytes);
        var socket = new Uri(version.RootElement.GetProperty("webSocketDebuggerUrl").GetString()!);
        CdpConnection.ValidateLoopback(socket, "ws");
        if (socket.IdnHost != Endpoint.IdnHost || socket.Port != Endpoint.Port || !socket.AbsolutePath.StartsWith("/devtools/browser/", StringComparison.Ordinal))
            throw new MotorException("CDP WebSocket adresi izin verilen uç noktadan farklı.");
        await Cdp.ConnectAsync(socket, timeout.Token);
        var info = await Cdp.SendAsync("Browser.getVersion", token: timeout.Token);
        Identity = new(_expected!, info.GetProperty("product").GetString()!, info.GetProperty("protocolVersion").GetString()!);
        await VerifyIdentityAsync(timeout.Token);
        MacroTrace.Info("cdp", "identity.verified", "Electron tarayıcı kimliği doğrulandı.", new { pid = Identity.Process.ProcessId, exe = Identity.Process.ExecutablePath });
    }

    private void ValidateOsIdentity()
    {
        var current = ReadProcessIdentity(_expected!.ProcessId);
        if (current.StartTimeUtcTicks != _expected.StartTimeUtcTicks
            || !current.ExecutablePath.Equals(_expected.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            throw new MotorException("Hedef süreç kimliği değişti; işlem gönderilmedi.");
    }

    internal async Task VerifyIdentityAsync(CancellationToken token)
    {
        ValidateOsIdentity();
        var info = await Cdp.SendAsync("SystemInfo.getProcessInfo", token: token);
        var browsers = info.GetProperty("processInfo").EnumerateArray().Where(x => x.GetProperty("type").GetString() == "browser").ToArray();
        if (browsers.Length != 1 || browsers[0].GetProperty("id").GetDouble() != _expected!.ProcessId)
            throw new MotorException("CDP tarayıcı PID bilgisi beklenen işletim sistemi süreciyle eşleşmiyor.");
        var version = await Cdp.SendAsync("Browser.getVersion", token: token);
        if (version.GetProperty("product").GetString() != Identity.Product
            || version.GetProperty("protocolVersion").GetString() != Identity.ProtocolVersion)
            throw new MotorException("CDP tarayıcı kimliği değişti.");
    }

    public async Task<IReadOnlyList<(string TargetId, string Url)>> ListPagesAsync(CancellationToken token = default)
    {
        await VerifyIdentityAsync(token);
        var response = await Cdp.SendAsync("Target.getTargets", token: token);
        return response.GetProperty("targetInfos").EnumerateArray().Where(x => x.GetProperty("type").GetString() == "page")
            .Select(x => (x.GetProperty("targetId").GetString()!, x.GetProperty("url").GetString()!)).ToArray();
    }

    public async Task<ElectronAdapter> BindPageAsync(string targetId, CancellationToken token = default)
        => await ElectronAdapter.CreateAsync(this, targetId, token);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_owned != null)
        {
            bool confirmedExited = false;
            try
            {
                if (_owned.HasExited) { confirmedExited = true; lock(_diagnostics) _diagnostics.AppendLine("Süreç kendiliğinden kapandı; çıkış kodu: " + _owned.ExitCode); }
                else
                {
                    // One graceful close on the existing verified connection. No kill, reconnect or resend.
                    using var closeLimit = new CancellationTokenSource(3000);
                    await VerifyIdentityAsync(closeLimit.Token);
                    try { await Cdp.SendAsync("Browser.close", token: closeLimit.Token); } catch { /* Closing may disconnect before its reply. */ }
                    using var exitLimit = new CancellationTokenSource(10000);
                    try { await _owned.WaitForExitAsync(exitLimit.Token); } catch (OperationCanceledException) { }
                    confirmedExited = _owned.HasExited;
                    if (!confirmedExited) CleanupNotice = "Kendi başlatılan süreç kapanmadı; zorla sonlandırılmadı.";
                }
            }
            catch (Exception ex) { CleanupNotice = "Kendi süreci kapatılırken hata: " + ex.Message; }
            await Cdp.DisposeAsync();
            _owned.Dispose(); _owned = null;
            if (OwnedProfile != null)
            {
                string diagnosticPath = Path.Combine(Path.GetDirectoryName(OwnedProfile)!, Path.GetFileName(OwnedProfile) + ".log");
                string diagnostic; lock(_diagnostics) diagnostic = _diagnostics.ToString();
                await File.WriteAllTextAsync(diagnosticPath, diagnostic);
                if (RetainTemporaryProfile) { CleanupNotice += " Geçici profil kullanıcı kararı için saklandı: " + OwnedProfile; return; }
                if (!confirmedExited) { CleanupNotice += " Süreç kapanışı doğrulanamadığı için profil temizlenmedi."; return; }
                string resolvedProfile = Path.GetFullPath(OwnedProfile);
                if (Path.GetDirectoryName(resolvedProfile) != _ownedProfileRoot || !Guid.TryParseExact(Path.GetFileName(resolvedProfile), "N", out _)
                    || Directory.Exists(resolvedProfile) && new DirectoryInfo(resolvedProfile).LinkTarget != null) {
                    CleanupNotice += " Geçici profil yolu doğrulanamadı; silinmedi."; return;
                }
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    try { Directory.Delete(resolvedProfile, recursive: true); break; }
                    catch (IOException) { await Task.Delay(100); }
                    catch (UnauthorizedAccessException) { await Task.Delay(100); }
                }
                if (Directory.Exists(OwnedProfile)) CleanupNotice += " Geçici profil kilitli kaldı: " + OwnedProfile;
            }
        }
        else await Cdp.DisposeAsync();
    }
}
