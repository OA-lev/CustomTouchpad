#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

public sealed class ModulatorSonucu
{
    public bool Basarili { get; }
    public int Deger { get; }
    public string Hata { get; }
    private ModulatorSonucu(bool basarili, int deger, string hata) { Basarili = basarili; Deger = deger; Hata = hata; }
    public static ModulatorSonucu BasariliSonuc(int value) => new(true, Math.Clamp(value, 0, 100), "");
    public static ModulatorSonucu Basarisiz(string error) => new(false, 0, error);
}

public interface IModulatorBackend : IDisposable
{
    ModulatorSonucu Oku(string mode);
    ModulatorSonucu Yaz(string mode, int desired);
}

/// <summary>Two fixed command slots; never creates one task/thread for each movement sample.</summary>
public sealed class ModulatorWorker : IDisposable
{
    private sealed class ReadRequest
    {
        public long Generation;
        public TaskCompletionSource<ModulatorSonucu> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly record struct WriteRequest(int Value, long Generation);
    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Dictionary<string, ReadRequest> _reads = new();
    private readonly Dictionary<string, WriteRequest> _writes = new();
    private readonly Dictionary<string, long> _lastOperation = new();
    private readonly IModulatorBackend _backend;
    private readonly Func<bool> _outputsAllowed;
    private readonly int _volumeIntervalMs, _brightnessIntervalMs;
    private readonly Thread _thread;
    private ReadRequest? _activeRead;
    private long _generation;
    private bool _disposed;
    public event Action<string>? Error;
    public event Action<string, ModulatorSonucu>? Tamamlandi;

    public ModulatorWorker(IModulatorBackend backend, Func<bool> outputsAllowed, int volumeIntervalMs = 40, int brightnessIntervalMs = 80)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _outputsAllowed = outputsAllowed ?? throw new ArgumentNullException(nameof(outputsAllowed));
        _volumeIntervalMs = Math.Max(1, volumeIntervalMs); _brightnessIntervalMs = Math.Max(1, brightnessIntervalMs);
        _thread = new Thread(Run) { IsBackground = true, Name = "Touchpad volume/brightness" };
        if (OperatingSystem.IsWindows()) _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public Task<ModulatorSonucu> OkuAsync(string mode)
    {
        if (!ValidMode(mode)) return Task.FromResult(ModulatorSonucu.Basarisiz("Unsupported slider mode."));
        lock (_gate)
        {
            if (_disposed) return Task.FromResult(ModulatorSonucu.Basarisiz("Slider service is closed."));
            if (_reads.TryGetValue(mode, out var existing)) return existing.Completion.Task;
            var request = new ReadRequest { Generation = _generation };
            _reads[mode] = request; _wake.Set(); return request.Completion.Task;
        }
    }

    public void Yaz(string mode, int desired)
    {
        if (!ValidMode(mode)) { NotifyError("Unsupported slider mode."); return; }
        lock (_gate)
        {
            if (_disposed) return;
            _writes[mode] = new WriteRequest(Math.Clamp(desired, 0, 100), _generation);
            _wake.Set();
        }
    }

    public void CancelPending()
    {
        lock (_gate)
        {
            _generation++;
            foreach (var read in _reads.Values) read.Completion.TrySetResult(Cancelled());
            _reads.Clear(); _writes.Clear(); _activeRead?.Completion.TrySetResult(Cancelled());
            if (!_disposed) _wake.Set();
        }
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                string? mode = null; ReadRequest? read = null; WriteRequest write = default;
                int wait = Timeout.Infinite;
                lock (_gate)
                {
                    if (_disposed) return;
                    foreach (string candidate in new[] { "Volume", "Brightness" })
                    {
                        if (!_reads.ContainsKey(candidate) && !_writes.ContainsKey(candidate)) continue;
                        int interval = candidate == "Brightness" ? _brightnessIntervalMs : _volumeIntervalMs;
                        long remaining = _lastOperation.TryGetValue(candidate, out long at) ? interval - (Environment.TickCount64 - at) : 0;
                        if (remaining > 0) { wait = wait == Timeout.Infinite ? (int)remaining : Math.Min(wait, (int)remaining); continue; }
                        mode = candidate;
                        if (_reads.Remove(candidate, out read)) _activeRead = read;
                        else { write = _writes[candidate]; _writes.Remove(candidate); }
                        break;
                    }
                }
                if (mode == null) { _wake.WaitOne(wait); continue; }
                long generation = read?.Generation ?? write.Generation;
                ModulatorSonucu result;
                if (!IsCurrent(generation)) result = Cancelled();
                else if (!Allowed()) result = ModulatorSonucu.Basarisiz("Slider outputs are disabled in this mode.");
                else
                {
                    try { result = read != null ? _backend.Oku(mode) : _backend.Yaz(mode, write.Value); }
                    catch (Exception ex) { result = ModulatorSonucu.Basarisiz("Slider operation failed: " + ex.Message); }
                    lock (_gate) _lastOperation[mode] = Environment.TickCount64;
                }
                bool current;
                lock (_gate)
                {
                    current = !_disposed && generation == _generation;
                    if (ReferenceEquals(_activeRead, read)) _activeRead = null;
                }
                if (!current) { read?.Completion.TrySetResult(Cancelled()); continue; }
                read?.Completion.TrySetResult(result);
                if (!result.Basarili) NotifyError(result.Hata);
                if (read == null) NotifyComplete(mode, result);
            }
        }
        catch (Exception ex) { NotifyError("Slider service stopped: " + ex.Message); }
        finally
        {
            lock (_gate)
            {
                _disposed = true;
                foreach (var read in _reads.Values) read.Completion.TrySetResult(Cancelled());
                _reads.Clear(); _writes.Clear(); _activeRead?.Completion.TrySetResult(Cancelled()); _activeRead = null;
            }
            try { _backend.Dispose(); } catch { }
            _wake.Dispose();
        }
    }

    public bool IsClosed { get { lock (_gate) return _disposed; } }
    private bool Allowed() { try { return _outputsAllowed(); } catch { return false; } }
    private bool IsCurrent(long generation) { lock (_gate) return !_disposed && generation == _generation; }
    private static bool ValidMode(string mode) => mode == "Volume" || mode == "Brightness";
    private static ModulatorSonucu Cancelled() => ModulatorSonucu.Basarisiz("Slider operation cancelled.");
    private void NotifyError(string error) { try { Error?.Invoke(error); } catch { } }
    private void NotifyComplete(string mode, ModulatorSonucu result) { try { Tamamlandi?.Invoke(mode, result); } catch { } }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _generation++;
            foreach (var read in _reads.Values) read.Completion.TrySetResult(Cancelled());
            _reads.Clear(); _writes.Clear(); _activeRead?.Completion.TrySetResult(Cancelled());
            _disposed = true; _wake.Set();
        }
        // Do not join an unresponsive device provider from the UI thread.
    }
}

public static class ModulatorDenetleyici
{
    private static Func<bool> _outputsAllowed = () => false;
    private static readonly object WorkerGate = new();
    private static ModulatorWorker? _worker;
    private static bool _shutdown;
    // A worker that died on an unexpected error is replaced on next use; only Shutdown is final.
    private static ModulatorWorker? Current(bool create)
    {
        lock (WorkerGate)
        {
            if (_shutdown || !create || (_worker != null && !_worker.IsClosed)) return _worker;
            var worker = new ModulatorWorker(new WindowsModulatorBackend(), () => OutputsAllowed());
            worker.Error += message => { try { Error?.Invoke(message); } catch { } };
            worker.Tamamlandi += (mode, result) => { try { Tamamlandi?.Invoke(mode, result); } catch { } };
            return _worker = worker;
        }
    }
    public static Func<bool> OutputsAllowed { get => Volatile.Read(ref _outputsAllowed); set => Volatile.Write(ref _outputsAllowed, value ?? (() => false)); }
    public static event Action<string>? Error;
    public static event Action<string, ModulatorSonucu>? Tamamlandi;
    public static Task<ModulatorSonucu> OkuAsync(string mode) =>
        Current(true)?.OkuAsync(mode) ?? Task.FromResult(ModulatorSonucu.Basarisiz("Slider service is closed."));
    public static void Yaz(string mode, int desired) => Current(true)?.Yaz(mode, desired);
    public static void CancelPending() => Current(false)?.CancelPending();
    public static void Shutdown()
    {
        ModulatorWorker? worker;
        lock (WorkerGate) { _shutdown = true; worker = _worker; }
        worker?.Dispose();
    }
}

internal sealed class WindowsModulatorBackend : IModulatorBackend
{
    public ModulatorSonucu Oku(string mode) => mode == "Volume" ? Volume(null) : mode == "Brightness" ? Brightness(null) : ModulatorSonucu.Basarisiz("Unsupported slider mode.");
    public ModulatorSonucu Yaz(string mode, int desired) => mode == "Volume" ? Volume(desired) : mode == "Brightness" ? Brightness(desired) : ModulatorSonucu.Basarisiz("Unsupported slider mode.");
    public void Dispose() { }

    private static ModulatorSonucu Volume(int? desired)
    {
        object? enumeratorObject = null, volumeObject = null; IMMDevice? device = null;
        try
        {
            Type? type = Type.GetTypeFromCLSID(new Guid("bcde0395-e52f-467c-8e3d-c4579291692e"));
            enumeratorObject = type == null ? null : Activator.CreateInstance(type);
            if (enumeratorObject is not IMMDeviceEnumerator enumerator) return ModulatorSonucu.Basarisiz("Default audio device not found.");
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0, 1, out device));
            if (device == null) return ModulatorSonucu.Basarisiz("Audio output is not connected.");
            Guid iid = new("5CDF2C82-841E-4546-9722-0CF74078229A");
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out volumeObject));
            if (volumeObject is not IAudioEndpointVolume volume) return ModulatorSonucu.Basarisiz("Volume control is not supported.");
            if (desired.HasValue) { Guid context = Guid.Empty; Marshal.ThrowExceptionForHR(volume.SetMasterVolumeLevelScalar(Math.Clamp(desired.Value, 0, 100) / 100f, ref context)); }
            Marshal.ThrowExceptionForHR(volume.GetMasterVolumeLevelScalar(out float actual));
            if (!float.IsFinite(actual)) return ModulatorSonucu.Basarisiz("Audio device reported an invalid level.");
            return ModulatorSonucu.BasariliSonuc((int)Math.Round(actual * 100f));
        }
        catch (Exception ex) { return ModulatorSonucu.Basarisiz("Ses denetlenemedi: " + ex.Message); }
        finally { Release(volumeObject); Release(device); Release(enumeratorObject); }
    }

    private static ModulatorSonucu Brightness(int? desired)
    {
        try
        {
            if (desired.HasValue)
            {
                bool supported = false;
                using var searcher = BrightnessSearcher("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
                using var rows = searcher.Get();
                foreach (ManagementObject row in rows)
                {
                    using (row)
                    {
                        object? status = row.InvokeMethod("WmiSetBrightness", new object[] { (uint)0, (byte)Math.Clamp(desired.Value, 0, 100) });
                        if (status != null && Convert.ToUInt32(status) != 0) return ModulatorSonucu.Basarisiz("Display rejected the brightness command.");
                        supported = true; break;
                    }
                }
                if (!supported) return ModulatorSonucu.Basarisiz("WMI brightness control is not supported on this display.");
            }
            using var read = BrightnessSearcher("SELECT * FROM WmiMonitorBrightness WHERE Active = TRUE");
            using var values = read.Get();
            foreach (ManagementObject row in values)
            {
                using (row)
                {
                    if (row["CurrentBrightness"] is object value) return ModulatorSonucu.BasariliSonuc(Convert.ToInt32(value));
                }
            }
            return ModulatorSonucu.Basarisiz("This display does not provide valid brightness information.");
        }
        catch (Exception ex) { return ModulatorSonucu.Basarisiz("Could not control brightness: " + ex.Message); }
    }

    private static ManagementObjectSearcher BrightnessSearcher(string query) => new(
        new ManagementScope(@"\\.\root\WMI", new ConnectionOptions { Timeout = TimeSpan.FromSeconds(2) }),
        new SelectQuery(query), new System.Management.EnumerationOptions { ReturnImmediately = false, Timeout = TimeSpan.FromSeconds(2) });
    private static void Release(object? instance)
    {
        if (instance == null || !Marshal.IsComObject(instance)) return;
        try { Marshal.ReleaseComObject(instance); } catch (InvalidComObjectException) { }
    }
}
