using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using WinAudio = Windows.Media.Audio;
using WinCapture = Windows.Media.Capture;
using WinDevices = Windows.Media.Devices;
using WinEnum = Windows.Devices.Enumeration;
using WinRender = Windows.Media.Render;
using WinStorage = Windows.Storage;

namespace CustomTouchpad;

// Ses efektleri (soundboard). Gizlilik: mikrofon sesi kaydedilmez, diske yazılmaz, yalnız canlı yönlendirilir;
// ses dosyası yolları duruma/günlüğe yazılmaz (yalnız ses adı).

public enum SoundRepeatMode { Restart, Overlap, Toggle }

public sealed record SoundItem(string Id, string Name, string FileName)
{
    public double Gain { get; init; } = 1.0;
    public SoundRepeatMode Mode { get; init; } = SoundRepeatMode.Restart;
    public bool Loop { get; init; }
}

public sealed record SoundDevice(string Id, string Name);

public sealed record SoundAddResult(SoundItem? Item, string? Error);

public interface ISoundVoice
{
    string SoundId { get; }
    void Stop(double fadeMs);
    bool Playing { get; }
}

public interface ISoundOutput : IDisposable
{
    // Hata metni (Türkçe) ya da null.
    Task<string?> InitializeAsync(string? deviceId);
    ISoundVoice Play(string soundId, string filePath, double gain, bool loop);
    void StopAll(double fadeMs);
    bool Ready { get; }
    bool MicrophoneAttached => false;
    // Hazır ama kısıtlı çalışma (ör. mikrofon erişimi yok) için uyarı; yoksa null.
    string? Warning { get; }
    event Action<ISoundVoice>? VoiceEnded;
    event Action? OutputFaulted { add { } remove { } }
}

internal sealed class SoundLibrary
{
    public const long MaxFileBytes = 25L << 20; // 25 MB
    public const int MaxSounds = 200;
    public const int MaxNameLength = 100;
    public static readonly IReadOnlyList<string> Extensions = new[] { ".mp3", ".wav", ".flac", ".m4a", ".aac" };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private List<SoundItem> _items = new();

    public string CatalogPath { get; }
    public string SoundsDirectory { get; }
    // Katalog okunamadıysa dolu; bu durumda katalog dosyasının üzerine yazılmaz.
    public string? Error { get; private set; }
    public event Action? Changed;

    public SoundLibrary(string catalogPath, string soundsDirectory)
    {
        if (string.IsNullOrWhiteSpace(catalogPath)) throw new ArgumentException("Catalog path cannot be empty.", nameof(catalogPath));
        if (string.IsNullOrWhiteSpace(soundsDirectory)) throw new ArgumentException("Sounds folder cannot be empty.", nameof(soundsDirectory));
        CatalogPath = Path.GetFullPath(catalogPath);
        SoundsDirectory = Path.GetFullPath(soundsDirectory);
        Load();
    }

    public IReadOnlyList<SoundItem> Items { get { lock (_sync) return _items.ToArray(); } }

    public SoundItem? Find(string id)
    {
        lock (_sync) return _items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.Ordinal));
    }

    public SoundItem? FindByName(string name)
    {
        string key = (name ?? "").Trim();
        lock (_sync) return _items.FirstOrDefault(i => string.Equals(i.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    public string FilePath(SoundItem item) => Path.Combine(SoundsDirectory, item.FileName);

    public void Reload()
    {
        Load();
        Changed?.Invoke();
    }

    private void Load()
    {
        lock (_sync)
        {
            _items = new List<SoundItem>();
            Error = null;
            try
            {
                if (!File.Exists(CatalogPath)) return;
                var catalog = JsonSerializer.Deserialize<Catalog>(File.ReadAllBytes(CatalogPath), JsonOptions)
                    ?? throw new InvalidDataException("Catalog is empty.");
                var items = catalog.sesler ?? new List<SoundItem>();
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var ids = new HashSet<string>(StringComparer.Ordinal);
                if (items.Count > MaxSounds) throw new InvalidDataException("Too many sounds in catalog.");
                foreach (var item in items)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Name)
                        || string.IsNullOrWhiteSpace(item.FileName) || !string.Equals(Path.GetFileName(item.FileName), item.FileName, StringComparison.Ordinal)
                        || !Extensions.Contains(Path.GetExtension(item.FileName).ToLowerInvariant())
                        || !ids.Add(item.Id) || !names.Add(item.Name)
                        || double.IsNaN(item.Gain) || item.Gain < 0 || item.Gain > 4 || !Enum.IsDefined(item.Mode))
                        throw new InvalidDataException("Invalid catalog entry.");
                }
                _items = items;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
            {
                _items = new List<SoundItem>();
                Error = "Could not read sound catalog; file preserved, changes will not be saved (" + ex.GetType().Name + ").";
            }
        }
    }

    public SoundAddResult Add(string sourcePath, string? name = null)
    {
        string displayName = CleanName(name ?? Path.GetFileNameWithoutExtension(sourcePath ?? ""));
        SoundItem item;
        lock (_sync)
        {
            if (Error != null) return new(null, Error);
            string ext = Path.GetExtension(sourcePath ?? "").ToLowerInvariant();
            if (!Extensions.Contains(ext))
                return new(null, $"'{displayName}': unsupported format (only mp3, wav, flac, m4a, aac).");
            long length;
            try
            {
                var info = new FileInfo(sourcePath!);
                if (!info.Exists) return new(null, $"'{displayName}': file not found.");
                length = info.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return new(null, $"'{displayName}': could not read file."); }
            if (length > MaxFileBytes) return new(null, $"'{displayName}': file exceeds the 25 MB limit.");
            if (length == 0) return new(null, $"'{displayName}': file is empty.");
            if (_items.Count >= MaxSounds) return new(null, $"At most {MaxSounds} sounds can be added.");

            string unique = UniqueName(displayName);
            string id = Guid.NewGuid().ToString("N");
            item = new SoundItem(id, unique, id + ext);
            string target = FilePath(item);
            try
            {
                Directory.CreateDirectory(SoundsDirectory);
                File.Copy(sourcePath!, target, overwrite: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                TryDelete(target);
                return new(null, $"'{unique}': could not copy file (access or disk error).");
            }

            var candidate = new List<SoundItem>(_items) { item };
            string? saveError = Save(candidate);
            if (saveError != null)
            {
                TryDelete(target);
                return new(null, saveError);
            }
            _items = candidate;
        }
        Changed?.Invoke();
        return new(item, null);
    }

    // Hata metni ya da null. Dosya kullanımdaysa katalogdan yine silinir; uyarı Warning'e yazılır.
    public string? Remove(string id, out string? warning)
    {
        warning = null;
        SoundItem? item;
        lock (_sync)
        {
            if (Error != null) return Error;
            item = _items.FirstOrDefault(i => i.Id == id);
            if (item == null) return "Sound not found.";
            var candidate = _items.Where(i => i.Id != id).ToList();
            string? saveError = Save(candidate);
            if (saveError != null) return saveError;
            _items = candidate;
            if (!TryDelete(FilePath(item))) warning = $"'{item.Name}' removed from catalog; file could not be deleted from disk because it is in use.";
        }
        Changed?.Invoke();
        return null;
    }

    // Ad/düzey/mod/döngü değişikliği.
    public string? Update(SoundItem item) => Update(item, out _);

    public string? Update(SoundItem item, out string? oldName)
    {
        oldName = null;
        ArgumentNullException.ThrowIfNull(item);
        lock (_sync)
        {
            if (Error != null) return Error;
            int index = _items.FindIndex(i => i.Id == item.Id);
            if (index < 0) return "Sound not found.";
            var old = _items[index];
            oldName = old.Name;
            if (double.IsNaN(item.Gain) || item.Gain < 0 || item.Gain > 4 || !Enum.IsDefined(item.Mode)) return "Invalid sound setting.";
            string nextName = string.IsNullOrWhiteSpace(item.Name) ? old.Name : CleanName(item.Name);
            if (!string.Equals(nextName, old.Name, StringComparison.OrdinalIgnoreCase)
                && _items.Any(i => i.Id != item.Id && string.Equals(i.Name, nextName, StringComparison.OrdinalIgnoreCase)))
                return $"Another sound named '{nextName}' already exists.";
            var updated = old with { Name = nextName, Gain = item.Gain, Mode = item.Mode, Loop = item.Loop };
            var candidate = new List<SoundItem>(_items) { [index] = updated };
            string? saveError = Save(candidate);
            if (saveError != null) return saveError;
            _items = candidate;
        }
        Changed?.Invoke();
        return null;
    }

    private string UniqueName(string name)
    {
        if (!_items.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))) return name;
        for (int n = 2; ; n++)
        {
            string candidate = $"{name} ({n})";
            if (!_items.Any(i => string.Equals(i.Name, candidate, StringComparison.OrdinalIgnoreCase))) return candidate;
        }
    }

    private static string CleanName(string name)
    {
        string cleaned = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length == 0) cleaned = "Ses";
        if (cleaned.Length > MaxNameLength) cleaned = cleaned.Substring(0, MaxNameLength).TrimEnd();
        return cleaned;
    }

    private string? Save(List<SoundItem> items)
    {
        string temporary = CatalogPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CatalogPath)!);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Catalog { surum = 1, sesler = items }, JsonOptions);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            File.Move(temporary, CatalogPath, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            TryDelete(temporary);
            return "Could not save sound catalog (" + ex.GetType().Name + ").";
        }
    }

    private static bool TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private sealed class Catalog
    {
        public int surum { get; set; } = 1;
        public List<SoundItem>? sesler { get; set; }
    }
}

internal sealed class SoundBoard : IDisposable
{
    public const int MaxVoices = 16;
    public const double FadeMs = 10;
    public const string StatusOn = "Broadcast active · VB-Cable";
    public const string StatusOff = "Broadcast off";
    public const string StatusMissing = "VB-Cable not found";
    public const string MicrophoneDenied = "Microphone access denied; broadcasting sound effects only.";

    private readonly Func<SoundLibrary> _library;
    private readonly Func<bool, bool, ISoundOutput> _factory; // (isBroadcast, withMicrophone)
    private readonly Func<Task<IReadOnlyList<SoundDevice>>> _renderDevices;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private readonly List<Playback> _playing = new();
    private ISoundOutput? _monitor;
    private ISoundOutput? _broadcast;
    private bool _broadcastWithMicrophone;
    private string? _monitorError;
    private long _order;
    private volatile bool _disposed;

    internal sealed record BroadcastStateSnapshot(bool OutputReady, bool MicrophoneRequested, bool MicrophoneConnected, string? Warning, string StatusText);

    private string _broadcastStatus = StatusOff;
    private Action? _broadcastFaultHandler;

    public string BroadcastStatus
    {
        get
        {
            ISoundOutput? b;
            string fallback;
            lock (_sync) { b = _broadcast; fallback = _broadcastStatus; }
            if (b == null) return fallback;
            if (!b.Ready)
                return "Broadcast stopped: " + (string.IsNullOrWhiteSpace(b.Warning) ? "audio device disconnected." : b.Warning);
            return StatusOn + (string.IsNullOrWhiteSpace(b.Warning) ? "" : " • " + b.Warning);
        }
        private set
        {
            lock (_sync) _broadcastStatus = value;
        }
    }

    public BroadcastStateSnapshot GetBroadcastState()
    {
        ISoundOutput? b;
        bool micReq;
        string fallback;
        lock (_sync)
        {
            b = _broadcast;
            micReq = _broadcastWithMicrophone;
            fallback = _broadcastStatus;
        }
        if (b == null) return new(false, false, false, null, fallback);
        if (!b.Ready)
        {
            string warn = string.IsNullOrWhiteSpace(b.Warning) ? "Audio device disconnected." : b.Warning;
            return new(false, micReq, false, warn, "Broadcast stopped: " + warn);
        }
        string status = StatusOn + (string.IsNullOrWhiteSpace(b.Warning) ? "" : " • " + b.Warning);
        return new(true, micReq, micReq && b.MicrophoneAttached, b.Warning, status);
    }

    public event Action? StatusChanged;

    public SoundBoard(Func<SoundLibrary> library, Func<bool, ISoundOutput> outputFactory, Func<Task<IReadOnlyList<SoundDevice>>> renderDevices)
        : this(library, (isBroadcast, _) => (outputFactory ?? throw new ArgumentNullException(nameof(outputFactory)))(isBroadcast), renderDevices)
    {
    }

    public SoundBoard(Func<SoundLibrary> library, Func<bool, bool, ISoundOutput> outputFactory, Func<Task<IReadOnlyList<SoundDevice>>> renderDevices)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _factory = outputFactory ?? throw new ArgumentNullException(nameof(outputFactory));
        _renderDevices = renderDevices ?? throw new ArgumentNullException(nameof(renderDevices));
    }

    public bool BroadcastActive { get { lock (_sync) return _broadcast?.Ready == true; } }

    public int ActiveCount { get { lock (_sync) { Prune(); return _playing.Count; } } }

    public bool IsPlaying(string soundId) { lock (_sync) { Prune(); return _playing.Any(p => p.SoundId == soundId); } }

    internal string[] PlayingIds() { lock (_sync) { Prune(); return _playing.Select(p => p.SoundId).Distinct(StringComparer.Ordinal).ToArray(); } }

    public static string? FindCableRenderName(IEnumerable<string> renderNames)
    {
        var cables = (renderNames ?? Array.Empty<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n) && n.Contains("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return cables.FirstOrDefault(n => !n.Contains("16 Ch", StringComparison.OrdinalIgnoreCase)) ?? cables.FirstOrDefault();
    }

    public Task ApplyAsync(JsonVeriModeli settings) => ApplyAsync(settings?.ses_yayin == true, settings?.ses_yayin_mikrofon == true);

    public Task ApplyAsync(bool broadcast) => ApplyAsync(broadcast, withMicrophone: true);

    // Tik değişince yayın grafiğini kurar/kaldırır. Hiçbir zaman fırlatmaz.
    public async Task ApplyAsync(bool broadcast, bool withMicrophone)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            if (!broadcast)
            {
                DisposeBroadcast();
                _broadcastWithMicrophone = false;
                BroadcastStatus = StatusOff;
                return;
            }
            ISoundOutput? current;
            lock (_sync) current = _broadcast;
            if (current != null && current.Ready && _broadcastWithMicrophone == withMicrophone) return;
            DisposeBroadcast();

            IReadOnlyList<SoundDevice> devices;
            try { devices = await _renderDevices().ConfigureAwait(false) ?? Array.Empty<SoundDevice>(); }
            catch (Exception ex)
            {
                MacroTrace.Warn("sound", "broadcast.devices-error", "Could not list audio output devices.", error: ex);
                BroadcastStatus = "Broadcast failed to start: could not list audio devices (" + ex.Message + ").";
                return;
            }
            if (_disposed) return;
            string? name = FindCableRenderName(devices.Select(d => d.Name));
            var device = name == null ? null : devices.First(d => d.Name == name);
            if (device == null) { BroadcastStatus = StatusMissing; return; }

            ISoundOutput? output = null;
            string? error;
            try
            {
                output = _factory(true, withMicrophone);
                error = await output.InitializeAsync(device.Id).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                try { output?.Dispose(); } catch (Exception) { }
                if (!_disposed) BroadcastStatus = "Broadcast failed to start: " + ex.Message;
                return;
            }
            if (_disposed || error != null || !output.Ready)
            {
                try { output.Dispose(); } catch (Exception) { }
                if (!_disposed)
                    BroadcastStatus = "Broadcast failed to start: " + (error ?? "output is not ready.");
                return;
            }
            bool attached = false;
            Action? faultHandler = null;
            lock (_sync)
            {
                if (!_disposed)
                {
                    var attachedOutput = output;
                    faultHandler = () =>
                    {
                        bool isCurrent;
                        lock (_sync) isCurrent = ReferenceEquals(_broadcast, attachedOutput);
                        if (!isCurrent || _disposed) return;
                        try { StatusChanged?.Invoke(); }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            MacroTrace.Limited("sound", "status-changed.error", "Ses durumu dinleyicisi hata verdi.", error: ex);
                        }
                    };
                    attachedOutput.VoiceEnded += OnVoiceEnded;
                    attachedOutput.OutputFaulted += faultHandler;
                    _broadcast = attachedOutput;
                    _broadcastFaultHandler = faultHandler;
                    _broadcastWithMicrophone = withMicrophone;
                    attached = true;
                }
            }
            if (!attached)
            {
                try { output.Dispose(); } catch (Exception) { }
                return;
            }
            BroadcastStatus = StatusOn + (output.Warning == null ? "" : " • " + output.Warning);
        }
        finally
        {
            _gate.Release();
            if (!_disposed)
            {
                try { StatusChanged?.Invoke(); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Limited("sound", "status-changed.error", "Ses durumu dinleyicisi hata verdi.", error: ex);
                }
            }
        }
    }

    public async Task<AutomationActionResult> PlayAsync(string soundId, bool monitorOnly = false)
    {
        var library = _library();
        var item = library.Find(soundId);
        if (item == null) return new(AutomationStatus.Failed, "Sound not found.");
        string path = library.FilePath(item);
        if (!File.Exists(path)) return new(AutomationStatus.Failed, $"Sound file not found: {item.Name}");

        await EnsureMonitorAsync().ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                if (_disposed) return new(AutomationStatus.Failed, "Sound engine is closed.");
                Prune();
                var same = _playing.Where(p => p.SoundId == item.Id).ToList();
                if (item.Mode == SoundRepeatMode.Toggle && same.Count > 0)
                {
                    foreach (var p in same) { p.Stop(FadeMs); _playing.Remove(p); }
                    return new(AutomationStatus.Dispatched, $"Stopped: {item.Name}", Sent: true);
                }
                if (item.Mode == SoundRepeatMode.Restart)
                    foreach (var p in same) { p.Stop(FadeMs); _playing.Remove(p); }

                var outputs = new List<ISoundOutput>();
                if (_monitor?.Ready == true) outputs.Add(_monitor);
                if (!monitorOnly && _broadcast?.Ready == true) outputs.Add(_broadcast);
                if (outputs.Count == 0)
                    return new(AutomationStatus.Failed, "Audio output is not ready: " + (_monitorError ?? "device could not be opened."));

                while (_playing.Count >= MaxVoices)
                {
                    var oldest = _playing.OrderBy(p => p.Order).First();
                    oldest.Stop(FadeMs);
                    _playing.Remove(oldest);
                }
                var playback = new Playback(item.Id, ++_order);
                foreach (var output in outputs) playback.Voices.Add(output.Play(item.Id, path, item.Gain, item.Loop));
                _playing.Add(playback);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new(AutomationStatus.Failed, $"Could not play sound: {item.Name} ({ex.GetType().Name})");
        }
        return new(AutomationStatus.Dispatched, $"Played: {item.Name}", Sent: true);
    }

    public AutomationActionResult Stop(string soundId)
    {
        var item = _library().Find(soundId);
        string name = item?.Name ?? "?";
        int count;
        lock (_sync)
        {
            Prune();
            var same = _playing.Where(p => p.SoundId == soundId).ToList();
            foreach (var p in same) { p.Stop(FadeMs); _playing.Remove(p); }
            count = same.Count;
        }
        return new(AutomationStatus.Dispatched, count > 0 ? $"Stopped: {name}" : $"Not playing: {name}", Sent: count > 0);
    }

    public AutomationActionResult StopAll()
    {
        List<Playback> all;
        ISoundOutput? monitor, broadcast;
        lock (_sync)
        {
            all = _playing.ToList();
            _playing.Clear();
            monitor = _monitor; broadcast = _broadcast;
        }
        foreach (var p in all) p.Stop(FadeMs);
        try { monitor?.StopAll(FadeMs); } catch (Exception) { }
        try { broadcast?.StopAll(FadeMs); } catch (Exception) { }
        return new(AutomationStatus.Dispatched, "All sounds stopped.", Sent: true);
    }

    private async Task EnsureMonitorAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            ISoundOutput? current;
            lock (_sync) current = _monitor;
            if (current != null && current.Ready) return;
            if (current != null)
            {
                lock (_sync) _monitor = null;
                current.VoiceEnded -= OnVoiceEnded;
                try { current.Dispose(); } catch (Exception) { }
            }
            ISoundOutput? output = null;
            string? error;
            try
            {
                output = _factory(false, false);
                error = await output.InitializeAsync(null).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                try { output?.Dispose(); } catch (Exception) { }
                if (!_disposed) _monitorError = "Could not initialize audio system: " + ex.Message;
                return;
            }
            if (_disposed || error != null || !output.Ready)
            {
                try { output.Dispose(); } catch (Exception) { }
                if (!_disposed) _monitorError = error ?? "Audio output is not ready.";
                return;
            }
            bool attached = false;
            lock (_sync)
            {
                if (!_disposed)
                {
                    output.VoiceEnded += OnVoiceEnded;
                    _monitor = output;
                    attached = true;
                }
            }
            if (!attached)
            {
                try { output.Dispose(); } catch (Exception) { }
                return;
            }
            _monitorError = null;
        }
        finally { _gate.Release(); }
    }

    private void DisposeBroadcast()
    {
        ISoundOutput? old;
        Action? faultHandler;
        lock (_sync) { old = _broadcast; faultHandler = _broadcastFaultHandler; _broadcast = null; _broadcastFaultHandler = null; }
        if (old == null) return;
        old.VoiceEnded -= OnVoiceEnded;
        if (faultHandler != null) old.OutputFaulted -= faultHandler;
        try { old.StopAll(0); } catch (Exception) { }
        try { old.Dispose(); } catch (Exception) { } // mikrofon girişi grafikle birlikte bırakılır
    }

    private void OnVoiceEnded(ISoundVoice voice)
    {
        lock (_sync) Prune();
    }

    private void Prune() => _playing.RemoveAll(p => !p.Playing);

    public void Dispose()
    {
        ISoundOutput? monitor;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _playing.Clear();
            monitor = _monitor; _monitor = null;
        }
        DisposeBroadcast();
        if (monitor != null)
        {
            monitor.VoiceEnded -= OnVoiceEnded;
            try { monitor.Dispose(); } catch (Exception) { }
        }
    }

    private sealed class Playback
    {
        public Playback(string soundId, long order) { SoundId = soundId; Order = order; }
        public string SoundId { get; }
        public long Order { get; }
        public List<ISoundVoice> Voices { get; } = new();
        public bool Playing => Voices.Any(v => v.Playing);
        public void Stop(double fadeMs)
        {
            foreach (var v in Voices.ToArray())
            {
                try { v.Stop(fadeMs); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Limited("sound", "voice.stop-error", "Sound stop call failed.", error: ex);
                }
            }
        }
    }
}

// Windows.Media.Audio.AudioGraph arka ucu: çıkış başına bir grafik, çalma başına bir dosya düğümü.
internal sealed class AudioGraphSoundOutput : ISoundOutput
{
    private readonly bool _withMicrophone;
    private readonly object _sync = new();
    private readonly List<GraphVoice> _voices = new();
    private WinAudio.AudioGraph? _graph;
    private WinAudio.AudioDeviceOutputNode? _output;
    private WinAudio.AudioDeviceInputNode? _microphone;
    private volatile bool _ready;
    private volatile bool _disposed;

    public AudioGraphSoundOutput(bool withMicrophone) => _withMicrophone = withMicrophone;

    public bool Ready => _ready;
    public bool MicrophoneAttached => _microphone != null;
    public string? Warning { get; private set; }
    public event Action<ISoundVoice>? VoiceEnded;
    public event Action? OutputFaulted;

    public static async Task<IReadOnlyList<SoundDevice>> FindRenderDevicesAsync()
    {
        var all = await WinEnum.DeviceInformation.FindAllAsync(WinDevices.MediaDevice.GetAudioRenderSelector()).AsTask().ConfigureAwait(false);
        return all.Where(d => d.IsEnabled).Select(d => new SoundDevice(d.Id, d.Name)).ToArray();
    }

    // --sound-probe: salt okunur tanı. Çıkış aygıtı adlarını listeler, AudioGraph + çıkış düğümünü kurar ama
    // grafiği BAŞLATMAZ (ses çalınmaz); mikrofon açılmaz. Dosya yolu yazmaz.
    internal static int RunProbe()
    {
        try
        {
            var devices = FindRenderDevicesAsync().GetAwaiter().GetResult();
            foreach (var d in devices) Console.WriteLine("Output device: " + d.Name);
            string? cable = SoundBoard.FindCableRenderName(devices.Select(d => d.Name));
            Console.WriteLine("VB-Cable seçimi: " + (cable ?? "(not found)"));
            foreach (var target in new[] { (string?)null, cable == null ? null : devices.First(d => d.Name == cable).Id }.Distinct())
            {
                string label = target == null ? "default" : "VB-Cable";
                var settings = new WinAudio.AudioGraphSettings(WinRender.AudioRenderCategory.Media) { QuantumSizeSelectionMode = WinAudio.QuantumSizeSelectionMode.LowestLatency };
                if (target != null) settings.PrimaryRenderDevice = WinEnum.DeviceInformation.CreateFromIdAsync(target).AsTask().GetAwaiter().GetResult();
                var created = WinAudio.AudioGraph.CreateAsync(settings).AsTask().GetAwaiter().GetResult();
                Console.WriteLine($"AudioGraph ({label}): {created.Status}");
                if (created.Status != WinAudio.AudioGraphCreationStatus.Success) continue;
                using var graph = created.Graph;
                var output = graph.CreateDeviceOutputNodeAsync().AsTask().GetAwaiter().GetResult();
                Console.WriteLine($"Output node ({label}): {output.Status}; sample rate {graph.EncodingProperties.SampleRate} Hz, quantum {graph.SamplesPerQuantum} samples, latency {graph.LatencyInSamples} samples");
                output.DeviceOutputNode?.Dispose();
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("Sound probe failed: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }

    public async Task<string?> InitializeAsync(string? deviceId)
    {
        if (_disposed) return "Audio output closed.";
        WinAudio.AudioGraph? graph = null;
        WinAudio.AudioDeviceOutputNode? output = null;
        try
        {
            var settings = new WinAudio.AudioGraphSettings(WinRender.AudioRenderCategory.Media)
            {
                QuantumSizeSelectionMode = WinAudio.QuantumSizeSelectionMode.LowestLatency
            };
            if (!string.IsNullOrEmpty(deviceId))
                settings.PrimaryRenderDevice = await WinEnum.DeviceInformation.CreateFromIdAsync(deviceId).AsTask().ConfigureAwait(false);
            var created = await WinAudio.AudioGraph.CreateAsync(settings).AsTask().ConfigureAwait(false);
            if (created.Status != WinAudio.AudioGraphCreationStatus.Success || created.Graph == null)
                return "Could not create audio graph (" + created.Status + ").";
            graph = created.Graph;
            var outputResult = await graph.CreateDeviceOutputNodeAsync().AsTask().ConfigureAwait(false);
            if (outputResult.Status != WinAudio.AudioDeviceNodeCreationStatus.Success || outputResult.DeviceOutputNode == null)
            {
                graph.Dispose();
                return "Could not open audio output device (" + outputResult.Status + ").";
            }
            output = outputResult.DeviceOutputNode;
            if (_withMicrophone) await AddMicrophoneAsync(graph, output).ConfigureAwait(false);
            graph.UnrecoverableErrorOccurred += (_, args) =>
            {
                _ready = false;
                Warning = "Audio device became unavailable (" + args.Error + ").";
                try { OutputFaulted?.Invoke(); } catch { }
            };
            lock (_sync)
            {
                if (_disposed) { _microphone?.Dispose(); _microphone = null; output.Dispose(); graph.Dispose(); return "Audio output was closed."; }
                _graph = graph; _output = output;
            }
            graph.Start();
            _ready = true;
            return null;
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_graph, graph)) _graph = null;
                if (ReferenceEquals(_output, output)) _output = null;
            }
            try { _microphone?.Dispose(); } catch (Exception) { }
            _microphone = null;
            try { output?.Dispose(); } catch (Exception) { }
            try { graph?.Dispose(); } catch (Exception) { }
            return "Audio engine failed to start (" + ex.GetType().Name + ": " + ex.Message + ").";
        }
    }

    private async Task AddMicrophoneAsync(WinAudio.AudioGraph graph, WinAudio.AudioDeviceOutputNode output)
    {
        try
        {
            string id = WinDevices.MediaDevice.GetDefaultAudioCaptureId(WinDevices.AudioDeviceRole.Default);
            if (string.IsNullOrEmpty(id)) { Warning = "Recording device not found; broadcasting sound effects only."; return; }
            var device = await WinEnum.DeviceInformation.CreateFromIdAsync(id).AsTask().ConfigureAwait(false);
            if (device.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase))
            {
                Warning = "Default recording device is VB-Cable; microphone skipped to prevent feedback.";
                return;
            }
            var result = await graph.CreateDeviceInputNodeAsync(WinCapture.MediaCategory.Other, graph.EncodingProperties, device).AsTask().ConfigureAwait(false);
            if (result.Status == WinAudio.AudioDeviceNodeCreationStatus.AccessDenied) { Warning = SoundBoard.MicrophoneDenied; return; }
            if (result.Status != WinAudio.AudioDeviceNodeCreationStatus.Success || result.DeviceInputNode == null)
            {
                Warning = "Microphone could not be opened (" + result.Status + "); broadcasting sound effects only.";
                return;
            }
            _microphone = result.DeviceInputNode;
            _microphone.AddOutgoingConnection(output);
        }
        catch (UnauthorizedAccessException) { Warning = SoundBoard.MicrophoneDenied; }
        catch (Exception ex) { Warning = "Microphone could not be opened (" + ex.GetType().Name + "); broadcasting sound effects only."; }
    }

    public ISoundVoice Play(string soundId, string filePath, double gain, bool loop)
    {
        var voice = new GraphVoice(this, soundId);
        WinAudio.AudioGraph? graph; WinAudio.AudioDeviceOutputNode? output;
        lock (_sync)
        {
            graph = _graph; output = _output;
            if (_ready && !_disposed && graph != null && output != null) _voices.Add(voice);
            else graph = null;
        }
        if (graph == null || output == null) { voice.Finish(); return voice; }
        _ = StartAsync(voice, graph, output, filePath, gain, loop);
        return voice;
    }

    private static async Task StartAsync(GraphVoice voice, WinAudio.AudioGraph graph, WinAudio.AudioDeviceOutputNode output, string filePath, double gain, bool loop)
    {
        try
        {
            var file = await WinStorage.StorageFile.GetFileFromPathAsync(filePath).AsTask().ConfigureAwait(false);
            var result = await graph.CreateFileInputNodeAsync(file).AsTask().ConfigureAwait(false);
            if (result.Status != WinAudio.AudioFileNodeCreationStatus.Success || result.FileInputNode == null)
            {
                MacroTrace.Warn("sound", "voice.file-node-failed", $"Could not open audio file node ({result.Status}).", new { soundId = voice.SoundId });
                voice.Finish();
                return;
            }
            var node = result.FileInputNode;
            node.LoopCount = loop ? null : 0;
            node.OutgoingGain = gain;
            node.FileCompleted += (_, _) => Task.Run(voice.Finish);
            if (!voice.Attach(node)) { try { node.Dispose(); } catch (Exception) { } return; }
            node.AddOutgoingConnection(output);
        }
        catch (Exception ex)
        {
            MacroTrace.Warn("sound", "voice.start-error", "Could not start audio playback.", new { soundId = voice.SoundId }, ex);
            voice.Finish();
        }
    }

    public void StopAll(double fadeMs)
    {
        GraphVoice[] voices;
        lock (_sync) voices = _voices.ToArray();
        foreach (var v in voices) v.Stop(fadeMs);
    }

    private void OnVoiceEnded(GraphVoice voice)
    {
        lock (_sync) _voices.Remove(voice);
        try { VoiceEnded?.Invoke(voice); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("sound", "voice-ended.error", "Sound end listener failed.", error: ex);
        }
    }

    public void Dispose()
    {
        GraphVoice[] voices;
        WinAudio.AudioGraph? graph; WinAudio.AudioDeviceOutputNode? output; WinAudio.AudioDeviceInputNode? microphone;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _ready = false;
            voices = _voices.ToArray();
            graph = _graph; output = _output; microphone = _microphone;
            _graph = null; _output = null; _microphone = null;
        }
        foreach (var v in voices) v.Finish();
        try { graph?.Stop(); } catch (Exception) { }
        try { microphone?.Dispose(); } catch (Exception) { }
        try { output?.Dispose(); } catch (Exception) { }
        try { graph?.Dispose(); } catch (Exception) { }
    }

    private sealed class GraphVoice : ISoundVoice
    {
        private readonly object _lock = new();
        private readonly AudioGraphSoundOutput _owner;
        private WinAudio.AudioFileInputNode? _node;
        private bool _stopping, _ended;

        public GraphVoice(AudioGraphSoundOutput owner, string soundId) { _owner = owner; SoundId = soundId; }

        public string SoundId { get; }
        public bool Playing { get { lock (_lock) return !_stopping && !_ended; } }

        public bool Attach(WinAudio.AudioFileInputNode node)
        {
            lock (_lock)
            {
                if (_stopping || _ended) return false;
                _node = node;
                return true;
            }
        }

        // Tık sesi olmasın: düzey 5 adımda sıfıra iner, sonra düğüm durdurulur ve bırakılır.
        public void Stop(double fadeMs)
        {
            WinAudio.AudioFileInputNode? node;
            lock (_lock)
            {
                if (_stopping || _ended) return;
                _stopping = true;
                node = _node;
            }
            if (node == null) { Finish(); return; } // oluşturma sürüyor; Attach reddedip düğümü bırakır
            _ = Task.Run(async () =>
            {
                try
                {
                    if (fadeMs > 0)
                    {
                        const int steps = 5;
                        double start = node.OutgoingGain;
                        int delay = Math.Max(1, (int)Math.Round(fadeMs / steps));
                        for (int i = 1; i <= steps; i++)
                        {
                            node.OutgoingGain = start * (steps - i) / steps;
                            await Task.Delay(delay).ConfigureAwait(false);
                        }
                    }
                    node.Stop();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MacroTrace.Limited("sound", "voice.fade-stop-error", "Could not fade out and stop sound.", new { soundId = SoundId }, ex);
                }
                Finish();
            });
        }

        public void Finish()
        {
            WinAudio.AudioFileInputNode? node;
            lock (_lock)
            {
                if (_ended) return;
                _ended = true;
                node = _node; _node = null;
            }
            if (node != null) { try { node.Dispose(); } catch (Exception) { } }
            _owner.OnVoiceEnded(this);
        }
    }
}

internal static class SoundEngine
{
    private static readonly object Sync = new();
    private static SoundLibrary? _library;
    private static SoundBoard? _board;

    public static SoundLibrary Library
    {
        get
        {
            lock (Sync)
            {
                string settings = AyarlarYoneticisi.DosyaYolu;
                string catalog = Path.GetFullPath(settings + ".sounds.json");
                if (_library == null || !string.Equals(_library.CatalogPath, catalog, StringComparison.OrdinalIgnoreCase))
                    _library = new SoundLibrary(catalog, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settings)) ?? ".", "sesler"));
                return _library;
            }
        }
    }

    // Tembel: oluşturmak ses aygıtını açmaz; çıkışlar ilk çalmada / yayın ayarında açılır.
    public static SoundBoard Board
    {
        get
        {
            lock (Sync)
                return _board ??= new SoundBoard(() => Library, (isBroadcast, withMic) => new AudioGraphSoundOutput(isBroadcast && withMic), AudioGraphSoundOutput.FindRenderDevicesAsync);
        }
    }

    public static bool BoardCreated { get { lock (Sync) return _board != null; } }

    public static void Shutdown()
    {
        SoundBoard? board;
        lock (Sync) { board = _board; _board = null; }
        try { board?.Dispose(); } catch (Exception) { }
    }

    // Oyun korumasında izin verilen tek makro türü: Sistem makrosu ve bütün adımları sound.* komutu ya da Bekleme.
    internal static bool IsSoundOnlyMacro(AutomationMacroDefinition d)
    {
        if (d?.Target == null || d.Target.Technology != AutomationTechnology.System || d.Steps == null || d.Steps.Count == 0) return false;
        foreach (var step in d.Steps)
        {
            if (step == null) return false;
            if (step.Kind == WindowsStepKind.Delay) continue;
            if (step.Kind != WindowsStepKind.SystemCommand) return false;
            if (!SystemCommandCall.TryParse(step.Text, out var call, out _)) return false;
            if (!call.Id.StartsWith("sound.", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }
}

internal sealed class SoundCommandProvider : ISystemCommandProvider
{
    public const string CategoryName = "Soundboard";
    private readonly Func<SoundLibrary> _library;
    private readonly Func<SoundBoard> _board;

    public SoundCommandProvider(Func<SoundLibrary>? library = null, Func<SoundBoard>? board = null)
    {
        _library = library ?? (() => SoundEngine.Library);
        _board = board ?? (() => SoundEngine.Board);
    }

    // Her erişimde kütüphanedeki güncel ses adları.
    public IReadOnlyList<SystemCommandInfo> Commands
    {
        get
        {
            string[] names;
            try { names = _library().Items.Select(i => i.Name).ToArray(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MacroTrace.Limited("sound", "catalog.read-error", "Could not read sound library names.", error: ex);
                names = Array.Empty<string>();
            }
            var sound = new SystemCommandParam("sound", "Sound", "choice", Required: true, Choices: names);
            return new SystemCommandInfo[]
            {
                new("sound.play", CategoryName, "Play sound clip", "Plays a sound clip from your library (also routed to VB-Cable when broadcast is on).", new[] { sound }),
                new("sound.stop", CategoryName, "Stop sound clip", "Stops playing instances of the selected sound clip.", new[] { sound }),
                new("sound.stopAll", CategoryName, "Stop all sound clips", "Stops every currently playing sound clip.", Array.Empty<SystemCommandParam>())
            };
        }
    }

    public async Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(call);
        token.ThrowIfCancellationRequested();
        switch (call.Id)
        {
            case "sound.play":
            case "sound.stop":
            {
                string name = call.Args != null && call.Args.TryGetValue("sound", out var value) && value != null ? value.Trim() : "";
                var item = _library().FindByName(name);
                if (item == null) return new AutomationActionResult(AutomationStatus.Failed, "Sound not found.");
                if (call.Id == "sound.stop") return _board().Stop(item.Id);
                return await _board().PlayAsync(item.Id).ConfigureAwait(false);
            }
            case "sound.stopAll":
                return _board().StopAll();
            default:
                return new AutomationActionResult(AutomationStatus.Unsupported, $"Unknown sound command: '{call.Id}'.");
        }
    }
}
