using System.Diagnostics;
using System.Drawing;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace CustomTouchpad;

// Opt-in acceptance only: visible browsers, fresh owned profiles, UIA through the production service.
// No CDP, extension, HTML parsing, keyboard/mouse injection, or access to an existing browser session.
internal static class WebLiveVerification
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static int Run(string directory)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        string folder = Path.GetFullPath(directory); Directory.CreateDirectory(folder);
        var results = new List<object>(); int passed = 0;
        var browsers = new[] {
            (Name: "chrome", Path: @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
            (Name: "edge", Path: @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe")
        };
        foreach (var browser in browsers)
        {
            string runFolder = Path.Combine(folder, browser.Name + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runFolder);
            string profile = Path.Combine(runFolder, "profile-" + Guid.NewGuid().ToString("N"));
            var trace = new List<object>(); bool ok = false; string error = "";
            Process? process = null;
            FixtureServer? server = null;
            try
            {
                if (!Environment.UserInteractive) throw new InvalidOperationException("Ortam kısıtı: etkileşimli masaüstü yok; tarayıcı başlatılmadı.");
                if (!File.Exists(browser.Path)) throw new FileNotFoundException("Kurulu tarayıcı bulunamadı; paket indirilmedi.", browser.Path);
                Directory.CreateDirectory(profile);
                string fixture = Path.Combine(runFolder, "fixture.html");
                File.WriteAllText(fixture, FixtureHtml, Encoding.UTF8);
                File.WriteAllText(Path.Combine(runFolder, "frame.html"), FrameHtml, Encoding.UTF8);
                // file:// frames can have opaque origins in Chromium. Serve our own files on loopback so
                // the iframe and parent really share an origin, without relaxing browser security flags.
                server = new FixtureServer(runFolder);
                var start = new ProcessStartInfo(browser.Path) { UseShellExecute = false, CreateNoWindow = false };
                foreach (string arg in new[] { "--user-data-dir=" + profile, "--no-first-run", "--no-default-browser-check", "--new-window", server.Url }) start.ArgumentList.Add(arg); if (browser.Name == "edge") start.ArgumentList.Insert(1, "--inprivate"); // a fresh Edge profile otherwise signs in to the Windows account and syncs
                process = Process.Start(start) ?? throw new InvalidOperationException("Yalıtılmış tarayıcı başlatılamadı.");
                IntPtr window = IntPtr.Zero;
                Until(() => { process.Refresh(); window = process.MainWindowHandle; return window != IntPtr.Zero && Title(window).Contains("web-w1:", StringComparison.Ordinal); }, 15000,
                    "Ortam kısıtı veya başlangıç hatası: kendi tarayıcı penceresi/yerel fikstür görünmedi.");
                // Pin to the exact process we launched, also proving its private profile from its command line.
                if (!ProfileProcesses(profile).Contains(process.Id)) throw new InvalidOperationException("Başlatılan sürecin geçici profil komut satırı doğrulanamadı.");
                using var service = new WindowsMacroService(Path.Combine(runFolder, "test.windows.json"), () => new WindowsUiaDriver(), () => true);
                WindowsInspection? inspection = null;
                Until(() => {
                    inspection = service.InspectAsync(window).GetAwaiter().GetResult();
                    return inspection.Elements.Any(e => e.Selector.Web && e.Selector.AutomationId == "invoke");
                }, 12000, "UIA web ağacı hazır olmadı; hiçbir işlem gönderilmedi.");
                var captured = inspection!;
                if (captured.Target.ProcessId != process.Id || captured.Target.Handle != window.ToInt64()) throw new InvalidOperationException("Pencere kimliği değişti.");
                File.WriteAllText(Path.Combine(runFolder, "inspection.json"), JsonSerializer.Serialize(captured, Json));
                WindowsElementInfo One(string id) => captured.Elements.Single(e => e.Selector.Web && e.Selector.AutomationId == id);
                var invoke = One("invoke"); var input = One("controlled"); var check = One("check"); var spa = One("redraw");
                var unstable = One(":r7:"); var frame = One("frame-button"); var row = One("row-199");
                trace.Add(new { name = "row-199 keşif", row.Bounds, row.Actions, row.Method, row.Selector });
                var twins = captured.Elements.Where(e => e.Selector.Web && e.ControlType == "Button" && e.Name == "Aynı düğme").ToArray();
                Require(twins.Length == 2, "Aynı adlı iki düğme keşfedilemedi.");
                Require(input.Selector.Name == "Kontrollü metin" && input.Selector.Ancestors.Count == 0, "Web edit etiketi/zinciri yanlış yakalandı.");
                var canvas = One("canvas");
                Require(!canvas.Actions.Contains(WindowsStepKind.InvokeElement) && !canvas.Actions.Contains(WindowsStepKind.SetText), "Semantiksiz canvas eylemi var sayıldı.");
                trace.Add(new { name = "canvas_yalnız_gözlem", passed = true });

                WindowsRunResult Run(WindowsElementSelector selector, WindowsStepKind kind, string text = "", bool reject = false)
                {
                    var definition = new WindowsMacroDefinition { Name = "Yalıtılmış web kabulü", Target = captured.Target,
                        Steps = new() { new(kind, selector, text) { AvailableActions = new() { kind }, TimeoutMs = 7000 } } };
                    // Persistence is part of the production path; runtime identity cannot bypass semantic resolution.
                    service.Save(definition);
                    var loaded = service.Definitions.Single(d => d.Id == definition.Id);
                    var clock = Stopwatch.StartNew();
                    var result = service.RunAsync(loaded).GetAwaiter().GetResult();
                    trace.Add(new { name = kind.ToString(), selector, result, elapsedMs = clock.ElapsedMilliseconds, title = Title(window) });
                    if (!reject && result.Status is not (WindowsRunStatus.Verified or WindowsRunStatus.Dispatched))
                    {
                        // Diagnose discovery versus pattern/read-back failure without sending another action.
                        try {
                            var failed = service.InspectAsync(window).GetAwaiter().GetResult();
                            File.WriteAllText(Path.Combine(runFolder, "failure-inspection.json"), JsonSerializer.Serialize(failed, Json));
                            trace.Add(new { name = "hata sonrası salt gözlem", failed.Notice,
                                candidates = failed.Elements.Where(e => e.Selector.AutomationId == selector.AutomationId).ToArray() });
                        }
                        catch (Exception ex) { trace.Add(new { name = "hata sonrası gözlem okunamadı", error = ex.Message }); }
                    }
                    if (!reject) Require(result.Status is WindowsRunStatus.Verified or WindowsRunStatus.Dispatched, result.Message);
                    return result;
                }
                void Effect(WindowsElementSelector selector, WindowsStepKind kind, string counter, string text = "", bool minimized = false)
                {
                    int before = State(window).GetProperty(counter).GetInt32();
                    var result = Run(selector, kind, text);
                    try { Until(() => State(window).GetProperty(counter).GetInt32() == before + 1, 3500, "Başlık sayacı işlemi doğrulamadı: " + counter); }
                    catch {
                        trace.Add(new { name = "etkisiz gönderim", counter, before, after = State(window), selector, result });
                        throw;
                    }
                    // Observe a quiet interval too: asynchronous duplicate dispatch must not pass as one effect.
                    Pump(180);
                    Require(State(window).GetProperty(counter).GetInt32() == before + 1 && result.Steps.Single().Sent, "Çift/eksik gönderim: " + counter);
                    if (minimized && kind is WindowsStepKind.SetText or WindowsStepKind.ToggleOn or WindowsStepKind.ToggleOff)
                        Require(result.Status == WindowsRunStatus.Dispatched && result.Steps.Single().Message == "Sayfa simge durumunda; işlem gönderildi, geri okuma yapılmadı.", "Simge durumunda geri okuma sonucu kullanıldı.");
                    trace.Add(new { name = "başlık_sayacı", counter, before, after = State(window), minimized });
                }

                // Exercise the real point picker once while visible; subsequent actions retain this captured selector.
                Native.ShowWindow(window, 9); Native.SetForegroundWindow(window);
                Until(() => Native.GetForegroundWindow() == window, 2000, "Ortam kısıtı: kendi tarayıcı penceresi öne getirilemedi.");
                var point = new Point(invoke.Bounds.Left + invoke.Bounds.Width / 2, invoke.Bounds.Top + invoke.Bounds.Height / 2);
                var picked = service.InspectPointAsync(window, point).GetAwaiter().GetResult().PointElement;
                Require(picked?.Selector.Web == true && WindowsSelectorMatching.Element(invoke.Selector, picked.Selector), "Nokta seçicisi web seçicisi üretmedi.");
                invoke = picked!;
                // Last list entry starts off screen; ScrollIntoView remains an explicit production action.
                Run(row.Selector, WindowsStepKind.ScrollIntoView);
                Effect(row.Selector, WindowsStepKind.InvokeElement, "list");
                Run(invoke.Selector, WindowsStepKind.ScrollIntoView);
                foreach (string mode in new[] { "önde", "örtülü", "simge" })
                {
                    using var cover = new Form { Text = "Yalnız web testinin örtü penceresi", TopMost = true,
                        StartPosition = FormStartPosition.Manual, Bounds = Screen.FromHandle(window).Bounds, BackColor = Color.DimGray };
                    Native.ShowWindow(window, 9);
                    if (mode == "önde") {
                        Native.SetForegroundWindow(window);
                        Until(() => Native.GetForegroundWindow() == window, 2000, "Ön plan doğrulanamadı.");
                    }
                    else if (mode == "örtülü") {
                        cover.Show(); cover.Activate(); Pump(150);
                        Require(Native.GetForegroundWindow() == cover.Handle && !Native.IsIconic(window), "Örtülü pencere koşulu doğrulanamadı.");
                    }
                    else { Native.ShowWindow(window, 6); Pump(150); Require(Native.IsIconic(window), "Simge durumu doğrulanamadı."); }
                    bool minimized = mode == "simge";
                    trace.Add(new { name = "koşul", mode, iconic = Native.IsIconic(window), foreground = Native.GetForegroundWindow().ToInt64() });
                    // Destroy and rebuild DOM before using the OLD selectors. New unnamed wrappers and React ids change.
                    Effect(spa.Selector, WindowsStepKind.InvokeElement, "redraw");
                    Effect(invoke.Selector, WindowsStepKind.InvokeElement, "invoke");
                    Effect(unstable.Selector, WindowsStepKind.InvokeElement, "unstable");
                    Effect(frame.Selector, WindowsStepKind.InvokeElement, "frame");
                    string value = "türkçe-ğüş-" + mode;
                    Effect(input.Selector, WindowsStepKind.SetText, "inputEvents", value, minimized);
                    Require(State(window).GetProperty("input").GetString() == value, "Kontrollü input uygulama state'i değişmedi.");
                    bool desired = !State(window).GetProperty("checked").GetBoolean();
                    Effect(check.Selector, desired ? WindowsStepKind.ToggleOn : WindowsStepKind.ToggleOff, "toggle", minimized: minimized);
                    Require(State(window).GetProperty("checked").GetBoolean() == desired, "Onay kutusunun uygulama durumu değişmedi.");
                    foreach (var twin in twins) {
                        string counter = twin.Selector.WebAnchors!.Any(a => a.AutomationId == "left") ? "left" : "right";
                        Effect(twin.Selector, WindowsStepKind.InvokeElement, counter);
                    }
                    string beforeAmbiguous = Title(window);
                    var ambiguous = Run(twins[0].Selector with { WebAnchors = Array.Empty<WindowsSelectorPart>() }, WindowsStepKind.InvokeElement, reject: true);
                    Require(ambiguous.Status == WindowsRunStatus.Failed && ambiguous.Steps.Count == 1 && !ambiguous.Steps[0].Sent
                        && ambiguous.Steps[0].Message.Contains("birden fazla", StringComparison.Ordinal), "Çift aday Ambiguous olarak reddedilmedi.");
                    Pump(180); Require(Title(window) == beforeAmbiguous, "Belirsiz seçici sayfaya işlem gönderdi.");
                    trace.Add(new { name = "belirsiz_aday_sıfır_gönderim", mode, passed = true });
                    Require(minimized ? Native.IsIconic(window) : mode != "örtülü" || Native.GetForegroundWindow() == cover.Handle, "İşlem pencere durumunu/odağını değiştirdi.");
                    cover.Close();
                }
                string beforeHost = Title(window);
                var wrongHost = Run(invoke.Selector with { WebHost = "https://different.invalid" }, WindowsStepKind.InvokeElement, reject: true);
                Require(wrongHost.Status == WindowsRunStatus.Failed && wrongHost.Steps.All(s => !s.Sent), "Başka kökenli seçici reddedilmedi.");
                Pump(180); Require(Title(window) == beforeHost, "Başka kökenli seçici işlem gönderdi.");
                trace.Add(new { name = "host_farkı_sıfır_gönderim", passed = true });
                trace.Add(new { name = "son_durum", state = State(window), version = FileVersionInfo.GetVersionInfo(browser.Path).FileVersion });
                ok = true;
            }
            catch (Exception ex) { error = ex.ToString(); Console.Error.WriteLine(browser.Name + ": " + ex.Message); }
            finally
            {
                process?.Dispose();
                try { CleanupProfile(runFolder, profile); }
                catch (Exception ex) { ok = false; error += "\nYalıtılmış profil temizliği: " + ex; }
                try { server?.Dispose(); }
                catch (Exception ex) { ok = false; error += "\nYerel fikstür sunucusu: " + ex; }
            }
            if (ok) passed++;
            var outcome = new { browser = browser.Name, passed = ok, error, runFolder, trace };
            results.Add(outcome);
            File.WriteAllText(Path.Combine(runFolder, "web-result.json"), JsonSerializer.Serialize(outcome, Json));
        }
        File.WriteAllText(Path.Combine(folder, "web-live-results.json"), JsonSerializer.Serialize(new { passed, total = browsers.Length, results,
            scope = "Yalnız kendi görünür, geçici profilli tarayıcıları; UIA üretim motoru; fiziksel AltGr ve gerçek React paketi sınanmaz." }, Json));
        Console.WriteLine($"Web live: {passed}/{browsers.Length}; {folder}");
        return passed == browsers.Length ? 0 : 1;
    }

    private static void Require(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
    private static string Title(IntPtr window) { var text = new StringBuilder(8192); Native.GetWindowText(window, text, text.Capacity); return text.ToString(); }
    private static JsonElement State(IntPtr window)
    {
        string title = Title(window); int start = title.IndexOf("web-w1:", StringComparison.Ordinal); int end = title.LastIndexOf('}');
        if (start < 0 || end < start) throw new InvalidOperationException("Fikstürün başlık durumu okunamadı.");
        using var json = JsonDocument.Parse(title[(start + 7)..(end + 1)]); return json.RootElement.Clone();
    }
    private static void Until(Func<bool> condition, int milliseconds, string message)
    {
        var watch = Stopwatch.StartNew();
        do { if (condition()) return; Pump(60); } while (watch.ElapsedMilliseconds < milliseconds);
        throw new InvalidOperationException(message);
    }
    private static void Pump(int milliseconds)
    {
        var watch = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(15); } while (watch.ElapsedMilliseconds < milliseconds);
    }
    private static List<int> ProfileProcesses(string profile)
    {
        var ids = new List<int>();
        using var query = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='chrome.exe' OR Name='msedge.exe'");
        using var entries = query.Get();
        foreach (ManagementObject entry in entries) using (entry) {
            string command = entry["CommandLine"] as string ?? "";
            // Exact argument matching avoids prefixes; no process tree killing or executable-name based fallback.
            if (Arguments(command).Any(arg => arg.Equals("--user-data-dir=" + profile, StringComparison.OrdinalIgnoreCase)))
                ids.Add(checked((int)(uint)entry["ProcessId"]));
        }
        return ids;
    }
    private static string[] Arguments(string command)
    {
        if (command.Length == 0) return Array.Empty<string>();
        IntPtr argv = Native.CommandLineToArgvW(command, out int count);
        if (argv == IntPtr.Zero) throw new InvalidOperationException("Süreç komut satırı ayrıştırılamadı; süreç kapatılmadı.");
        try { return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "").ToArray(); }
        finally { Native.LocalFree(argv); }
    }
    private static void CleanupProfile(string runFolder, string profile)
    {
        string full = Path.GetFullPath(profile), root = Path.GetFullPath(runFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Require(full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(full).StartsWith("profile-", StringComparison.Ordinal), "Profil yolu test klasörünün dışında; temizlik reddedildi.");
        if (!Directory.Exists(full)) return;
        var watch = Stopwatch.StartNew();
        do {
            var ids = ProfileProcesses(full);
            if (ids.Count == 0) break;
            foreach (int id in ids) {
                // Re-read immediately before closing. Never terminate a child solely because of its parent PID.
                if (!ProfileProcesses(full).Contains(id)) continue;
                try { using var owned = Process.GetProcessById(id); owned.Kill(entireProcessTree: false); owned.WaitForExit(500); }
                catch (ArgumentException) { /* Exited between verified enumeration and opening the process. */ }
            }
            Pump(100);
        } while (watch.ElapsedMilliseconds < 6000);
        Require(ProfileProcesses(full).Count == 0, "Kendi profil süreçleri kapanmadı; profil silinmedi.");
        // The absolute deletion target was checked above and no other directory is ever removed.
        Directory.Delete(full, recursive: true);
    }

    private sealed class FixtureServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        public string Url { get; }
        public FixtureServer(string folder)
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/fixture.html";
            // A tiny local fixture server, not a DOM/HTML parser. Only these two generated files are served.
            _loop = Task.Run(async () => {
                try {
                    while (!_stop.IsCancellationRequested) {
                        using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                        try {
                        await using var stream = client.GetStream();
                        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                        requestTimeout.CancelAfter(3000);
                        using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                        string request = await reader.ReadLineAsync(requestTimeout.Token) ?? "";
                        int headerSize = request.Length;
                        while (true) {
                            string? line = await reader.ReadLineAsync(requestTimeout.Token);
                            if (string.IsNullOrEmpty(line)) break;
                            headerSize += line.Length;
                            if (headerSize > 16384) throw new IOException("Yerel fikstür istek başlığı çok uzun.");
                        }
                        string? file = request.StartsWith("GET /fixture.html ", StringComparison.Ordinal) ? "fixture.html"
                            : request.StartsWith("GET /frame.html ", StringComparison.Ordinal) ? "frame.html" : null;
                        byte[] body = file == null ? Array.Empty<byte>() : File.ReadAllBytes(Path.Combine(folder, file));
                        byte[] header = Encoding.ASCII.GetBytes($"HTTP/1.1 {(file == null ? "404 Not Found" : "200 OK")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(header, requestTimeout.Token); await stream.WriteAsync(body, requestTimeout.Token);
                        } catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { }
                          catch (IOException) { /* A browser may abandon a speculative connection; accept the next request. */ }
                    }
                } catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
                  catch (SocketException) when (_stop.IsCancellationRequested) { }
            });
        }
        public void Dispose()
        {
            _stop.Cancel(); _listener.Stop();
            try { _loop.GetAwaiter().GetResult(); } finally { _stop.Dispose(); }
        }
    }

    private static class Native
    {
        [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr CommandLineToArgvW(string command, out int count);
        [DllImport("kernel32.dll")] internal static extern IntPtr LocalFree(IntPtr memory);
    }

    private const string FrameHtml = """
        <!doctype html><html lang="tr"><meta charset="utf-8"><title>Çerçeve</title>
        <button id="frame-button" onclick="parent.hit('frame',event)">Çerçeve düğmesi</button></html>
        """;
    private const string FixtureHtml = """
        <!doctype html><html lang="tr"><head><meta charset="utf-8"><title>web-w1</title>
        <style>body{font:16px sans-serif}button,input{margin:8px}#rows{height:140px;overflow:auto}li{height:30px}iframe{height:80px}</style></head>
        <body><h1>Yalıtılmış UIA web kabulü</h1><div id="app"></div><output id="status" aria-live="polite"></output>
        <script>
        const state={invoke:0,inputEvents:0,input:'',toggle:0,checked:false,redraw:0,left:0,right:0,frame:0,list:0,unstable:0,trusted:false};
        function publish(){document.title='web-w1:'+JSON.stringify(state);document.getElementById('status').textContent=JSON.stringify(state);}
        function hit(key,event){state[key]++;state.trusted=!!event?.isTrusted;publish();}
        function controlled(event){state.input=event.target.value;state.inputEvents++;publish();queueMicrotask(()=>{document.getElementById('controlled').value=state.input;});}
        function render(){
          const app=document.getElementById('app');
          app.innerHTML=`<div ${state.redraw?'role="group" aria-label="Yeni sarmalayıcı"':''}><section role="group" aria-label="Form" id="form">
          <button id="invoke" onclick="hit('invoke',event)">Deney düğmesi</button>
          <input id="controlled" aria-label="Kontrollü metin" oninput="controlled(event)">
          <label><input id="check" type="checkbox" onchange="state.checked=this.checked;hit('toggle',event)">Deney kutusu</label>
          <button id="redraw" onclick="state.redraw++;render();publish()">SPA yeniden çiz</button>
          <button id=":r${7+state.redraw}:" onclick="hit('unstable',event)">Değişken kimlik</button>
          <section role="group" id="left" aria-label="Sol kapsayıcı"><button onclick="hit('left',event)">Aynı düğme</button></section>
          <section role="group" id="right" aria-label="Sağ kapsayıcı"><button onclick="hit('right',event)">Aynı düğme</button></section>
          <iframe title="Aynı kökenli çerçeve" src="frame.html"></iframe>
          <ul id="rows" aria-label="İki yüz satır">${Array.from({length:200},(_,i)=>`<li><button id="row-${i}" onclick="hit('list',event)">Satır ${i}</button></li>`).join('')}</ul>
          <canvas id="canvas" aria-label="Semantiksiz çizim" width="180" height="40"></canvas></section></div>`;
          document.getElementById('controlled').value=state.input;document.getElementById('check').checked=state.checked;
          const ctx=document.getElementById('canvas').getContext('2d');ctx.fillText('UIA eylemi olmayan çizim',8,24);
        }
        render();publish();
        </script></body></html>
        """;
}
