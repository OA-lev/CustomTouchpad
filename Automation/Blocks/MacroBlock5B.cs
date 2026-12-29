using System.Globalization;
using System.Runtime.InteropServices;

namespace CustomTouchpad;

// blok-5 B: mikrofon, ses çıkışı aygıtı, sesli okuma, durum sakla/geri getir, ekranda büyük yazı.
// Aygıt, konuşucu ve pencere işleri küçük arayüzlerin arkasında durur; testler yalnız sahtelerini kullanır.
internal interface IAudioControl
{
    bool GetMicMute(); void SetMicMute(bool mute);
    int GetMicVolume() => 50;
    void SetMicVolume(int percent) { }
    IReadOnlyList<string> OutputDevices(); string DefaultOutputDevice(); void SetDefaultOutput(string deviceName);
    int GetSystemVolume(); void SetSystemVolume(int percent);
    bool GetSystemMute(); void SetSystemMute(bool mute);
    int GetExternalBrightness(); void SetExternalBrightness(int percent);
}
internal interface ISpeaker
{
    IReadOnlyList<string> Voices(); string? TurkishVoice();
    // Okuma bitene kadar bekler; iptalde susturur ve OperationCanceledException fırlatır.
    void Speak(string text, string? voice, int rate, CancellationToken token);
}
internal interface IOverlayWindow { void Show(); void Close(); }
internal interface IMacroAudioHost { IAudioControl Audio { get; } }
internal interface IMacroSpeechHost { ISpeaker Speaker { get; } }
internal interface IMacroOverlayHost { void ShowOverlay(string text, int seconds, string size, string position); }
internal interface IMacroStateHost { MacroStateService States { get; } }

// Adlı ses durumları yalnız N çalışırken yaşar; makrolar arası ortaktır (blok-4 zamanlayıcı deposu gibi).
internal sealed class MacroStateService
{
    internal static readonly MacroStateService Shared = new();
    internal const string DefaultName = "önceki";
    private sealed record Snapshot(int? Volume, bool? Mute, bool? MicMute, int? Brightness);
    private readonly object _sync = new();
    private readonly Dictionary<string, Snapshot> _items = new(StringComparer.OrdinalIgnoreCase);
    private static string Norm(string name) => name.Trim().Length == 0 ? DefaultName : name.Trim();
    private static T? Try<T>(Func<T> read, List<string> failed, string field) where T : struct { try { return read(); } catch (Exception ex) when (ex is not OperationCanceledException) { failed.Add(field); return null; } }
    // Her alan ayrı okunur; okunamayan alan atlanır ve sayılır.
    internal (int Saved, IReadOnlyList<string> Unreadable) Save(string name, IAudioControl audio) {
        name = Norm(name); var failed = new List<string>();
        var snap = new Snapshot(Try(audio.GetSystemVolume, failed, "volume"), Try(audio.GetSystemMute, failed, "mute"), Try(audio.GetMicMute, failed, "microphone"), Try(audio.GetExternalBrightness, failed, "brightness"));
        int saved = 4 - failed.Count;
        if (saved == 0) throw new InvalidDataException("Could not read any audio state fields; nothing saved.");
        lock (_sync) {
            if (!_items.ContainsKey(name) && _items.Count >= 32) throw new InvalidDataException("Maximum of 32 saved states allowed.");
            _items[name] = snap;
        }
        return (saved, failed);
    }
    internal (int Restored, IReadOnlyList<string> Skipped) Restore(string name, IAudioControl audio) {
        name = Norm(name); Snapshot snap;
        lock (_sync) snap = _items.TryGetValue(name, out var s) ? s : throw new InvalidDataException($"No saved state named '{name}'; run 'Save audio state' first.");
        var skipped = new List<string>(); int restored = 0;
        void Apply(string field, bool has, Action write) {
            if (!has) { skipped.Add(field); return; }
            try { write(); restored++; } catch (Exception ex) when (ex is not OperationCanceledException) { skipped.Add(field); }
        }
        Apply("volume", snap.Volume.HasValue, () => audio.SetSystemVolume(snap.Volume!.Value));
        Apply("mute", snap.Mute.HasValue, () => audio.SetSystemMute(snap.Mute!.Value));
        Apply("microphone", snap.MicMute.HasValue, () => audio.SetMicMute(snap.MicMute!.Value));
        Apply("brightness", snap.Brightness.HasValue, () => audio.SetExternalBrightness(snap.Brightness!.Value));
        return (restored, skipped);
    }
    internal bool Has(string name) { lock (_sync) return _items.ContainsKey(Norm(name)); }
    internal void Clear() { lock (_sync) _items.Clear(); }
}

// Aynı anda en çok bir kaplama: yenisi eskisini kapatıp yerine geçer. İş parçacığı sorumluluğu çağırana (arayüz iş parçacığı) aittir.
internal sealed class MacroOverlayManager(Func<string, int, string, string, IOverlayWindow> factory)
{
    private IOverlayWindow? _current;
    internal IOverlayWindow? Current => _current;
    internal void Present(string text, int seconds, string size, string position) {
        var old = _current; _current = null;
        if (old != null) { try { old.Close(); } catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { } }
        var window = factory(text, seconds, size, position);
        _current = window; window.Show();
    }
    internal void Closed(IOverlayWindow window) { if (ReferenceEquals(_current, window)) _current = null; }
}

internal static class MacroBlock5B
{
    internal static readonly string[] MicStates = { "sessiz", "açık", "değiştir" };
    internal const string DefaultOverlaySize = "büyük";
    internal static readonly string[] OverlaySizes = { "küçük", "büyük", "çok büyük" };
    internal static readonly string[] OverlayPositions = { "orta", "üst", "alt", "sağ alt" };
    internal static string NormalizeOverlaySize(string? size)
        => string.IsNullOrWhiteSpace(size) || string.Equals(size, "orta", StringComparison.OrdinalIgnoreCase)
            ? DefaultOverlaySize
            : size;
    private static SystemCommandParam P(string id, string label, string kind = "text", bool required = false, string[]? choices = null, int min = 0, int max = 100) => new(id, label, kind, required, choices, min, max);
    private static SystemCommandInfo C(string id, string cat, string title, string description, params SystemCommandParam[] p) => new(id, cat, title, description, p);
    internal static readonly SystemCommandInfo[] Commands = {
        C("audio.micMute", "Audio & Media", "Mute / unmute microphone", "Mutes, unmutes, or toggles the default microphone.", P("state", "Microphone", "choice", false, MicStates)),
        C("audio.adjustMicVolume", "Audio & Media", "Adjust microphone volume", "Raises or lowers the default microphone input level by a percentage.", P("delta", "Change % (e.g. 5 or -5)", "int", true, null, -50, 50)),
        C("audio.setOutputDevice", "Audio & Media", "Select audio output", "Changes the default Windows speaker or headset output device.", P("deviceName", "Device", "device", true)),
        C("speech.say", "Prompts & Alerts", "Speak text", "Reads text or {{variable}} aloud using Windows Speech (SAPI) and waits until finished.", P("text", "Text", "text", true), P("voice", "Voice (blank for default)"), P("rate", "Speed (−5…5)", "int", false, null, -5, 5)),
        C("state.save", "Audio & Media", "Save audio state", "Temporarily saves system volume, mute, microphone mute, and external brightness in memory under 'Name'.", P("name", "Name (default: previous)")),
        C("state.restore", "Audio & Media", "Restore audio state", "Restores audio, microphone, and brightness settings saved under the same 'Name'.", P("name", "Name (default: previous)")),
        C("overlay.show", "Prompts & Alerts", "Show on-screen alert", "Displays a brief on-screen message at the selected position and size.", P("text", "Text", "text", true), P("seconds", "Duration (s, 1–30)", "int", false, null, 1, 30), P("size", "Size", "choice", false, OverlaySizes), P("position", "Position", "choice", false, OverlayPositions))
    };
    internal static bool Handles(string id) => Commands.Any(c => c.Id == id);
    internal const int MaxSpeechLength = 5000, MaxOverlayLength = 200;

    internal static string? Validation(SystemCommandCall call) {
        string A(string key) => call.Args.GetValueOrDefault(key, "");
        switch (call.Id) {
            case "speech.say": return A("text").Length > MaxSpeechLength ? "Text to speak is too long." : null;
            case "overlay.show": return A("text").Length > MaxOverlayLength ? "On-screen message is too long." : null;
            case "state.save": case "state.restore": return A("name").Length > 64 ? "State name is too long." : null;
        }
        return null;
    }

    private static T Need<T>(object host, string what) where T : class => host as T ?? throw new InvalidDataException($"This environment does not support {what}.");

    internal static Task<AutomationActionResult> Execute(AutomationStep step, SystemCommandCall c, MacroValues values, IMacroLocalHost host, CancellationToken token) {
        if (SystemCommandRegistry.Validate(c) is { } error) throw new InvalidDataException(error);
        string A(string key, string fallback = "") => c.Args.GetValueOrDefault(key, fallback) is { Length: > 0 } v ? v : fallback;
        token.ThrowIfCancellationRequested();
        switch (c.Id) {
            case "audio.micMute": return Task.FromResult(MicMute(Need<IMacroAudioHost>(host, "audio devices").Audio, A("state", "sessiz")));
            case "audio.adjustMicVolume": return Task.FromResult(AdjustMicVolume(Need<IMacroAudioHost>(host, "audio devices").Audio, A("delta", "5")));
            case "audio.setOutputDevice": return Task.FromResult(SetOutput(Need<IMacroAudioHost>(host, "audio devices").Audio, A("deviceName")));
            case "speech.say": return Say(Need<IMacroSpeechHost>(host, "speech output").Speaker, A("text"), A("voice"), A("rate", "0"), token);
            case "state.save": {
                var (saved, unreadable) = Need<IMacroStateHost>(host, "audio state saving").States.Save(A("name"), Need<IMacroAudioHost>(host, "audio devices").Audio);
                return Done($"Audio state saved: {saved} field(s)" + (unreadable.Count > 0 ? $", unreadable: {string.Join(", ", unreadable)}" : ""));
            }
            case "state.restore": {
                var (restored, skipped) = Need<IMacroStateHost>(host, "audio state saving").States.Restore(A("name"), Need<IMacroAudioHost>(host, "audio devices").Audio);
                if (restored == 0) throw new InvalidDataException("Could not restore any audio state fields: " + string.Join(", ", skipped));
                return Done($"Audio state restored: {restored} field(s)" + (skipped.Count > 0 ? $", skipped: {string.Join(", ", skipped)}" : ""), true);
            }
            case "overlay.show": {
                int seconds = int.Parse(A("seconds", "3"), CultureInfo.InvariantCulture);
                Need<IMacroOverlayHost>(host, "on-screen alerts").ShowOverlay(A("text"), seconds, NormalizeOverlaySize(A("size", DefaultOverlaySize)), A("position", "orta"));
                return Done("On-screen alert shown", true);
            }
            default: throw new InvalidDataException("Local command not found.");
        }
        static Task<AutomationActionResult> Done(string message, bool sent = false) => Task.FromResult(new AutomationActionResult(AutomationStatus.Verified, message, sent));
    }

    // Üç kip; sonra geri okunur, tutmazsa Uncertain.
    internal static AutomationActionResult MicMute(IAudioControl audio, string state) {
        if (!MicStates.Contains(state)) throw new InvalidDataException("Invalid microphone state.");
        bool want;
        try { want = state switch { "sessiz" => true, "açık" => false, _ => !audio.GetMicMute() }; }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new InvalidDataException("Could not read microphone state: " + ex.Message, ex); }
        try { audio.SetMicMute(want); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new InvalidDataException("Could not change microphone state: " + ex.Message, ex); }
        bool actual;
        try { actual = audio.GetMicMute(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new(AutomationStatus.Uncertain, "Microphone changed but readback failed", true); }
        return actual == want ? new(AutomationStatus.Verified, want ? "Microphone muted (verified)" : "Microphone unmuted (verified)", true)
            : new(AutomationStatus.Uncertain, "Microphone state did not match on readback", true);
    }

    internal static AutomationActionResult AdjustMicVolume(IAudioControl audio, string deltaText) {
        if (!int.TryParse(deltaText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delta))
            throw new InvalidDataException("Invalid microphone volume delta (e.g. 5 or -5).");
        delta = Math.Clamp(delta, -50, 50);
        int cur;
        try { cur = audio.GetMicVolume(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new InvalidDataException("Could not read microphone volume: " + ex.Message, ex); }
        int target = Math.Clamp(cur + delta, 0, 100);
        try { audio.SetMicVolume(target); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new InvalidDataException("Could not change microphone volume: " + ex.Message, ex); }
        int actual;
        try { actual = audio.GetMicVolume(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new(AutomationStatus.Uncertain, $"Microphone set to {target}% but readback failed.", true); }
        return new(AutomationStatus.Verified, $"Microphone volume set to {actual}%.", true);
    }

    // Tam ad eşleşmesi; arayüz hatasında yalnız hata (soru yok), gönderim sayılmaz.
    internal static AutomationActionResult SetOutput(IAudioControl audio, string deviceName) {
        string wanted = deviceName.Trim();
        IReadOnlyList<string> devices;
        try { devices = audio.OutputDevices(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new InvalidDataException("Could not list audio devices: " + ex.Message, ex); }
        int matches = devices.Count(d => d == wanted);
        if (matches == 0) throw new InvalidDataException($"Audio output device not found: {wanted}");
        if (matches > 1) throw new InvalidDataException($"Multiple audio devices share the name: {wanted}");
        try { audio.SetDefaultOutput(wanted); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new InvalidDataException("Could not change audio output device: " + ex.Message, ex); }
        string actual;
        try { actual = audio.DefaultOutputDevice(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new(AutomationStatus.Uncertain, "Audio output changed but readback failed", true); }
        return actual == wanted ? new(AutomationStatus.Verified, "Audio output changed: " + wanted + " (verified)", true)
            : new(AutomationStatus.Uncertain, "Audio output did not match on readback", true);
    }

    internal static async Task<AutomationActionResult> Say(ISpeaker speaker, string text, string voice, string rate, CancellationToken token) {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("Text to speak is empty.");
        if (!int.TryParse(rate, NumberStyles.Integer, CultureInfo.InvariantCulture, out int speed) || speed is < -5 or > 5) throw new InvalidDataException("Speed must be between −5 and 5.");
        string? chosen = voice.Trim().Length > 0 ? voice.Trim() : speaker.TurkishVoice();
        if (voice.Trim().Length > 0 && !speaker.Voices().Contains(chosen!, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("Voice not found: " + chosen);
        await Task.Run(() => speaker.Speak(text, chosen, speed, token), CancellationToken.None).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(AutomationStatus.Verified, "Text spoken aloud", true);
    }
}

// ---- gerçek uygulamalar (testte kullanılmaz) ----
internal sealed class MacroOverlayForm : Form, IOverlayWindow
{
    internal const int NoActivate = 0x08000000, Transparent = 0x00000020, ToolWindow = 0x00000080, TopMostStyle = 0x00000008;
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly Action<IOverlayWindow>? _closed;
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= NoActivate | Transparent | ToolWindow | TopMostStyle; return p; } }
    internal int ExtendedStyles => CreateParams.ExStyle;
    internal MacroOverlayForm(string text, int seconds, string size, string position, Rectangle work, Action<IOverlayWindow>? closed = null) {
        _closed = closed;
        ShowInTaskbar = false; FormBorderStyle = FormBorderStyle.None; TopMost = true; StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(24, 24, 24); ForeColor = Color.White; Opacity = 0.85;
        var font = new Font("Segoe UI", size == "çok büyük" ? 96f : 48f, FontStyle.Bold, GraphicsUnit.Point); Font = font;
        const int pad = 28;
        var measured = TextRenderer.MeasureText(text, font, new Size(Math.Max(200, work.Width * 8 / 10), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        Size = new(Math.Min(work.Width, measured.Width + 2 * pad + 24), Math.Min(work.Height, measured.Height + 2 * pad + 8));
        int y = position switch { "üst" => work.Top + work.Height / 12, "alt" => work.Bottom - Height - work.Height / 12, _ => work.Top + (work.Height - Height) / 2 };
        Location = new(work.Left + (work.Width - Width) / 2, y);
        Controls.Add(new Label { Dock = DockStyle.Fill, Text = text, Font = font, TextAlign = ContentAlignment.MiddleCenter, Padding = Padding.Empty, UseCompatibleTextRendering = false });
        _timer.Interval = Math.Clamp(seconds, 1, 30) * 1000; _timer.Tick += (_, _) => Close(); Shown += (_, _) => _timer.Start();
        FormClosed += (_, _) => { _timer.Dispose(); font.Dispose(); _closed?.Invoke(this); };
    }
    void IOverlayWindow.Show() => Show();
    void IOverlayWindow.Close() { if (!IsDisposed) Close(); }
}

internal sealed class SapiSpeaker : ISpeaker
{
    internal static readonly SapiSpeaker Instance = new();
    private const int Async = 1, PurgeBeforeSpeak = 2;
    private static dynamic Create() {
        var type = Type.GetTypeFromProgID("SAPI.SpVoice") ?? throw new InvalidDataException("Windows Speech (SAPI) is not available on this PC.");
        return Activator.CreateInstance(type) ?? throw new InvalidDataException("Could not start Windows Speech (SAPI).");
    }
    private static IEnumerable<(dynamic Token, string Name, string Language)> Tokens(object comVoice) {
        dynamic voice = comVoice; dynamic all = voice.GetVoices(); int count = all.Count;
        for (int i = 0; i < count; i++) {
            dynamic t = all.Item(i); string language = ""; try { language = (string)t.GetAttribute("Language"); } catch (COMException) { }
            yield return (t, (string)t.GetDescription(), language);
        }
    }
    public IReadOnlyList<string> Voices() { dynamic v = Create(); try { return Tokens((object)v).Select(t => t.Name).ToList(); } finally { Marshal.FinalReleaseComObject(v); } }
    public string? TurkishVoice() { dynamic v = Create(); try { return Tokens((object)v).FirstOrDefault(t => t.Language.Split(';').Any(l => l.Trim().Equals("41F", StringComparison.OrdinalIgnoreCase))).Name; } finally { Marshal.FinalReleaseComObject(v); } }
    public void Speak(string text, string? voiceName, int rate, CancellationToken token) {
        dynamic v = Create();
        try {
            if (voiceName != null) { var match = Tokens((object)v).FirstOrDefault(t => t.Name.Equals(voiceName, StringComparison.OrdinalIgnoreCase)); if (match.Token == null) throw new InvalidDataException("Voice not found: " + voiceName); v.Voice = match.Token; }
            else if (Tokens((object)v).Any() == false) throw new InvalidDataException("No installed speech voices found.");
            v.Rate = Math.Clamp(rate, -5, 5);
            v.Speak(text, Async);
            try { while (!(bool)v.WaitUntilDone(100)) token.ThrowIfCancellationRequested(); token.ThrowIfCancellationRequested(); }
            catch (OperationCanceledException) { try { v.Speak("", PurgeBeforeSpeak); } catch (COMException) { } throw; }
        } finally { Marshal.FinalReleaseComObject(v); }
    }
}

internal sealed class RealAudioControl : IAudioControl
{
    internal static readonly RealAudioControl Instance = new();
    private const int Render = 0, Capture = 1, Console = 0, Communications = 2, Active = 1;
    private static readonly Guid VolumeIid = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out ICollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICollection { [PreserveSig] int GetCount(out uint count); [PreserveSig] int Item(uint index, out IDevice device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }
    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Sequential)] private struct PropVariant { public ushort Type, R1, R2, R3; public IntPtr Data1, Data2; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }
    // Belgesiz arayüz (IPolicyConfig, Vista düzeni): yalnız SetDefaultEndpoint kullanılır; öncesindeki yuvalar sıra için durur.
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr format);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultFormat, IntPtr format);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultPeriod, IntPtr defaultValue, IntPtr minimumValue);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr period);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);

    private static void Check(int hr, string what) { if (hr < 0) throw new InvalidDataException($"{what} (0x{hr:X8})"); }
    private static void Release(object? o) { if (o != null && Marshal.IsComObject(o)) { try { Marshal.FinalReleaseComObject(o); } catch (InvalidComObjectException) { } } }
    private static IEnumerator Enumerator() {
        var type = Type.GetTypeFromCLSID(new Guid("bcde0395-e52f-467c-8e3d-c4579291692e")) ?? throw new InvalidDataException("Audio device service is unavailable.");
        return Activator.CreateInstance(type) as IEnumerator ?? throw new InvalidDataException("Could not open audio device service.");
    }
    private static string DeviceId(IDevice device) { Check(device.GetId(out string id), "Could not read device ID"); return id; }
    private static string FriendlyName(IDevice device) {
        IPropertyStore? store = null;
        try {
            Check(device.OpenPropertyStore(0, out store), "Could not open device properties");
            var key = new PropertyKey { Format = new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
            Check(store.GetValue(ref key, out var value), "Could not read device name");
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Data1) ?? "" : ""; } finally { PropVariantClear(ref value); }
        } finally { Release(store); }
    }
    // Varsayılan uç noktanın IAudioEndpointVolume'u üzerinde iş yapar.
    private static T OnDefault<T>(int flow, int role, Func<IAudioEndpointVolume, T> work, string missing) {
        IEnumerator? e = null; IDevice? d = null; object? v = null;
        try {
            e = Enumerator();
            if (e.GetDefaultAudioEndpoint(flow, role, out d) != 0 || d == null) throw new InvalidDataException(missing);
            var iid = VolumeIid; Check(d.Activate(ref iid, 23, IntPtr.Zero, out v), "Could not open volume control");
            return work(v as IAudioEndpointVolume ?? throw new InvalidDataException("Volume control is not supported."));
        } finally { Release(v); Release(d); Release(e); }
    }
    // Varsayılan kayıt aygıtı: Console ve Communications aynıysa bir kez.
    private static List<string> CaptureIds() {
        IEnumerator? e = null; var ids = new List<string>();
        try {
            e = Enumerator();
            foreach (int role in new[] { Console, Communications }) {
                IDevice? d = null;
                try { if (e.GetDefaultAudioEndpoint(Capture, role, out d) == 0 && d != null) { string id = DeviceId(d); if (!ids.Contains(id)) ids.Add(id); } } finally { Release(d); }
            }
        } finally { Release(e); }
        if (ids.Count == 0) throw new InvalidDataException("Default microphone not found.");
        return ids;
    }
    private static T OnCaptureId<T>(string id, Func<IAudioEndpointVolume, T> work) {
        IEnumerator? e = null; IDevice? d = null; object? v = null;
        try {
            e = Enumerator(); Check(e.GetDevice(id, out d), "Could not open microphone");
            var iid = VolumeIid; Check(d.Activate(ref iid, 23, IntPtr.Zero, out v), "Could not open microphone control");
            return work(v as IAudioEndpointVolume ?? throw new InvalidDataException("Microphone control is not supported."));
        } finally { Release(v); Release(d); Release(e); }
    }
    public bool GetMicMute() { bool all = true; foreach (string id in CaptureIds()) all &= OnCaptureId(id, v => { Check(v.GetMute(out bool m), "Could not read microphone mute state"); return m; }); return all; }
    public void SetMicMute(bool mute) { foreach (string id in CaptureIds()) OnCaptureId(id, v => { var ctx = Guid.Empty; Check(v.SetMute(mute, ref ctx), "Could not change microphone mute state"); return true; }); }
    public int GetMicVolume() {
        int sum = 0, count = 0;
        foreach (string id in CaptureIds()) {
            sum += OnCaptureId(id, v => { Check(v.GetMasterVolumeLevelScalar(out float s), "Could not read microphone volume"); return (int)Math.Round(s * 100f); });
            count++;
        }
        return count == 0 ? 0 : (int)Math.Round(sum / (double)count);
    }
    public void SetMicVolume(int percent) {
        float scalar = Math.Clamp(percent, 0, 100) / 100f;
        foreach (string id in CaptureIds()) OnCaptureId(id, v => { var ctx = Guid.Empty; Check(v.SetMasterVolumeLevelScalar(scalar, ref ctx), "Could not set microphone volume"); return true; });
    }

    public IReadOnlyList<string> OutputDevices() {
        IEnumerator? e = null; ICollection? list = null; var names = new List<string>();
        try {
            e = Enumerator(); Check(e.EnumAudioEndpoints(Render, Active, out list), "Could not list audio devices");
            Check(list.GetCount(out uint count), "Could not count audio devices");
            for (uint i = 0; i < count; i++) { IDevice? d = null; try { Check(list.Item(i, out d), "Could not read audio device"); names.Add(FriendlyName(d)); } finally { Release(d); } }
        } finally { Release(list); Release(e); }
        return names;
    }
    public string DefaultOutputDevice() {
        IEnumerator? e = null; IDevice? d = null;
        try { e = Enumerator(); if (e.GetDefaultAudioEndpoint(Render, Console, out d) != 0 || d == null) throw new InvalidDataException("No default audio output device."); return FriendlyName(d); }
        finally { Release(d); Release(e); }
    }
    public void SetDefaultOutput(string deviceName) {
        IEnumerator? e = null; ICollection? list = null; object? policy = null;
        try {
            e = Enumerator(); Check(e.EnumAudioEndpoints(Render, Active, out list), "Could not list audio devices");
            Check(list.GetCount(out uint count), "Could not count audio devices"); string? id = null;
            for (uint i = 0; i < count && id == null; i++) { IDevice? d = null; try { Check(list.Item(i, out d), "Could not read audio device"); if (FriendlyName(d) == deviceName) id = DeviceId(d); } finally { Release(d); } }
            if (id == null) throw new InvalidDataException("Device not found.");
            var type = Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")) ?? throw new InvalidDataException("Audio output switching is not supported on this system.");
            policy = Activator.CreateInstance(type);
            if (policy is not IPolicyConfig config) throw new InvalidDataException("Audio output switching is not supported on this system.");
            foreach (int role in new[] { 0, 1, 2 }) Check(config.SetDefaultEndpoint(id, role), "Could not set default audio device");
        } catch (Exception ex) when (ex is COMException or InvalidCastException) { throw new InvalidDataException("Audio output switching failed: " + ex.Message, ex); }
        finally { Release(policy); Release(list); Release(e); }
    }
    public int GetSystemVolume() => OnDefault(Render, Console, v => { Check(v.GetMasterVolumeLevelScalar(out float s), "Could not read volume"); return (int)Math.Round(s * 100f); }, "Audio output is not connected.");
    public void SetSystemVolume(int percent) => OnDefault(Render, Console, v => { var ctx = Guid.Empty; Check(v.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, ref ctx), "Could not set volume"); return true; }, "Audio output is not connected.");
    public bool GetSystemMute() => OnDefault(Render, Console, v => { Check(v.GetMute(out bool m), "Could not read mute state"); return m; }, "Audio output is not connected.");
    public void SetSystemMute(bool mute) => OnDefault(Render, Console, v => { var ctx = Guid.Empty; Check(v.SetMute(mute, ref ctx), "Could not set mute state"); return true; }, "Audio output is not connected.");
    public int GetExternalBrightness() => MediaSystemProvider.ReadExternalBrightness();
    public void SetExternalBrightness(int percent) {
        var result = MediaSystemProvider.SetExternalBrightnessForState(percent);
        if (result.Status != AutomationStatus.Verified) throw new InvalidDataException(result.Message);
    }
}
