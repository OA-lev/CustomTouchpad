using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace CustomTouchpad;

internal sealed class MediaSystemProvider : ISystemCommandProvider
{
    public IReadOnlyList<SystemCommandInfo> Commands { get; } = new List<SystemCommandInfo>
    {
        new(
            "media.playPause",
            "Audio & Media",
            "Play / pause",
            "Starts or pauses media playback.",
            new[] { new SystemCommandParam("app", "App (e.g. spotify, chrome; blank for active session)", "text", false) }
        ),
        new(
            "media.next",
            "Audio & Media",
            "Next track",
            "Skips to the next track.",
            new[] { new SystemCommandParam("app", "App (e.g. spotify, chrome; blank for active session)", "text", false) }
        ),
        new(
            "media.previous",
            "Audio & Media",
            "Previous track",
            "Returns to the previous track.",
            new[] { new SystemCommandParam("app", "App (e.g. spotify, chrome; blank for active session)", "text", false) }
        ),
        new(
            "media.stop",
            "Audio & Media",
            "Stop media",
            "Stops media playback.",
            new[] { new SystemCommandParam("app", "App (e.g. spotify, chrome; blank for active session)", "text", false) }
        ),
        new(
            "audio.setAppVolume",
            "Audio & Media",
            "Set app volume",
            "Sets the volume level of the specified app.",
            new[]
            {
                new SystemCommandParam("app", "App process name (e.g. spotify, discord)", "text", true),
                new SystemCommandParam("level", "Level %", "int", true, null, 0, 100)
            }
        ),
        new(
            "audio.toggleAppMute",
            "Audio & Media",
            "Toggle app mute",
            "Mutes or unmutes the specified app.",
            new[]
            {
                new SystemCommandParam("app", "App process name (e.g. spotify, discord)", "text", true)
            }
        ),
        new(
            "audio.setSystemVolume",
            "Audio & Media",
            "Set system volume",
            "Sets the volume level of the default output device.",
            new[]
            {
                new SystemCommandParam("level", "Level %", "int", true, null, 0, 100)
            }
        ),
        new(
            "audio.toggleSystemMute",
            "Audio & Media",
            "Toggle system mute",
            "Mutes or unmutes the default output device.",
            Array.Empty<SystemCommandParam>()
        ),
        new(
            "display.externalBrightness",
            "System & Power",
            "Set external monitor brightness",
            "Adjusts brightness on DDC/CI-compatible external monitors.",
            new[]
            {
                new SystemCommandParam("level", "Level %", "int", true, null, 0, 100)
            }
        )
    };

    public async Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(call);
        token.ThrowIfCancellationRequested();

        try
        {
            return await Task.Run(async () =>
            {
                token.ThrowIfCancellationRequested();

                switch (call.Id)
                {
                    case "media.playPause":
                    case "media.next":
                    case "media.previous":
                    case "media.stop":
                    {
                        string? app = null;
                        if (call.Args != null && call.Args.TryGetValue("app", out var appVal))
                        {
                            app = appVal?.Trim();
                        }
                        return await ExecuteMediaCommandAsync(call.Id, app, token).ConfigureAwait(false);
                    }

                    case "audio.setAppVolume":
                    {
                        if (call.Args == null || !call.Args.TryGetValue("app", out var app) || string.IsNullOrWhiteSpace(app))
                            return new AutomationActionResult(AutomationStatus.Failed, "Application name was not specified.");
                        if (!call.Args.TryGetValue("level", out var levelStr) || !int.TryParse(levelStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level))
                            return new AutomationActionResult(AutomationStatus.Failed, "Invalid volume level.");

                        return ExecuteAppAudio(call.Id, app, level, token);
                    }

                    case "audio.toggleAppMute":
                    {
                        if (call.Args == null || !call.Args.TryGetValue("app", out var app) || string.IsNullOrWhiteSpace(app))
                            return new AutomationActionResult(AutomationStatus.Failed, "Application name was not specified.");

                        return ExecuteAppAudio(call.Id, app, 0, token);
                    }

                    case "audio.setSystemVolume":
                    {
                        if (call.Args == null || !call.Args.TryGetValue("level", out var levelStr) || !int.TryParse(levelStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level))
                            return new AutomationActionResult(AutomationStatus.Failed, "Invalid volume level.");

                        return ExecuteSystemAudio(call.Id, level, token);
                    }

                    case "audio.toggleSystemMute":
                    {
                        return ExecuteSystemAudio(call.Id, 0, token);
                    }

                    case "display.externalBrightness":
                    {
                        if (call.Args == null || !call.Args.TryGetValue("level", out var levelStr) || !int.TryParse(levelStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level))
                            return new AutomationActionResult(AutomationStatus.Failed, "Invalid brightness level.");

                        return SetExternalBrightness(level, token);
                    }

                    default:
                        return new AutomationActionResult(AutomationStatus.Unsupported, $"Desteklenmeyen komut: {call.Id}");
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (COMException cex)
        {
            return new AutomationActionResult(AutomationStatus.Failed, "System command COM error: " + cex.Message);
        }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Failed, "System command failed: " + ex.Message);
        }
    }

    private static async Task<AutomationActionResult> ExecuteMediaCommandAsync(string commandId, string? app, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        GlobalSystemMediaTransportControlsSession? targetSession = await MediaSessionResolver.ResolveAsync(app, token).ConfigureAwait(false);
        if (targetSession == null)
        {
            if (KnownMediaAppMatcher.IsAutoTarget(app))
            {
                SendVirtualMediaKey(commandId);
                return new AutomationActionResult(AutomationStatus.Dispatched, "Media key sent (no session found).", Sent: true);
            }
            return new AutomationActionResult(AutomationStatus.Failed, "No matching media session.");
        }

        bool success = false;
        switch (commandId)
        {
            case "media.playPause":
                success = await targetSession.TryTogglePlayPauseAsync().AsTask(token).ConfigureAwait(false);
                break;
            case "media.next":
                success = await targetSession.TrySkipNextAsync().AsTask(token).ConfigureAwait(false);
                break;
            case "media.previous":
                success = await targetSession.TrySkipPreviousAsync().AsTask(token).ConfigureAwait(false);
                break;
            case "media.stop":
                success = await targetSession.TryStopAsync().AsTask(token).ConfigureAwait(false);
                break;
        }

        if (success)
        {
            return new AutomationActionResult(AutomationStatus.Verified, "Medya komutu oturuma iletildi.", Sent: true);
        }
        else
        {
            return new AutomationActionResult(AutomationStatus.Failed, "Uygulama bu komutu desteklemiyor.");
        }
    }

    private static void SendVirtualMediaKey(string commandId)
    {
        byte vk = commandId switch
        {
            "media.playPause" => VK_MEDIA_PLAY_PAUSE,
            "media.next" => VK_MEDIA_NEXT_TRACK,
            "media.previous" => VK_MEDIA_PREV_TRACK,
            "media.stop" => VK_MEDIA_STOP,
            _ => 0
        };

        if (vk != 0)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
    }

    private static readonly Guid ClsidMmDeviceEnumerator = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly Guid IidAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    private static void SafeReleaseCom(object? comObj)
    {
        if (comObj == null) return;
        try { Marshal.ReleaseComObject(comObj); } catch { }
    }

    private static string? TryGetProcessName(uint pid)
    {
        if (pid == 0) return null;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return string.IsNullOrWhiteSpace(proc.ProcessName) ? null : proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private sealed class CoreAudioSessionScope : IDisposable
    {
        public object? EnumeratorObj;
        public IMMDevice? Device;
        public object? SessionManagerObj;
        public IAudioSessionEnumerator? SessionEnum;
        public readonly List<object> SessionObjects = new();
        public int Count;

        public void Dispose()
        {
            foreach (var obj in SessionObjects) SafeReleaseCom(obj);
            SafeReleaseCom(SessionEnum);
            SafeReleaseCom(SessionManagerObj);
            SafeReleaseCom(Device);
            SafeReleaseCom(EnumeratorObj);
        }
    }

    private sealed class CoreAudioEndpointScope : IDisposable
    {
        public object? EnumeratorObj;
        public IMMDevice? Device;
        public object? VolumeObj;
        public IAudioEndpointVolume? EndpointVolume;

        public void Dispose()
        {
            SafeReleaseCom(VolumeObj);
            SafeReleaseCom(Device);
            SafeReleaseCom(EnumeratorObj);
        }
    }

    private static bool TryOpenSessionScope(int dataFlow, bool throwOnHr, out CoreAudioSessionScope? scope, out string? errorMessage)
    {
        scope = null;
        errorMessage = null;
        var candidate = new CoreAudioSessionScope();
        try
        {
            Type? type = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
            candidate.EnumeratorObj = type == null ? null : Activator.CreateInstance(type);
            if (candidate.EnumeratorObj is not IMMDeviceEnumerator enumerator)
            {
                candidate.Dispose();
                errorMessage = "Default audio device not found.";
                return false;
            }

            int hr = enumerator.GetDefaultAudioEndpoint(dataFlow, 1, out candidate.Device);
            if (throwOnHr) Marshal.ThrowExceptionForHR(hr);
            if (hr != 0 || candidate.Device == null)
            {
                candidate.Dispose();
                errorMessage = "Audio output is not connected.";
                return false;
            }

            Guid iid = IidAudioSessionManager2;
            hr = candidate.Device.Activate(ref iid, 23, IntPtr.Zero, out candidate.SessionManagerObj);
            if (throwOnHr) Marshal.ThrowExceptionForHR(hr);
            if (hr != 0 || candidate.SessionManagerObj is not IAudioSessionManager2 sessionManager)
            {
                candidate.Dispose();
                errorMessage = "Audio session manager is not supported.";
                return false;
            }

            hr = sessionManager.GetSessionEnumerator(out candidate.SessionEnum);
            if (throwOnHr) Marshal.ThrowExceptionForHR(hr);
            if (hr != 0 || candidate.SessionEnum == null)
            {
                candidate.Dispose();
                errorMessage = "Could not retrieve audio session list.";
                return false;
            }

            hr = candidate.SessionEnum.GetCount(out candidate.Count);
            if (throwOnHr) Marshal.ThrowExceptionForHR(hr);
            if (hr != 0)
            {
                candidate.Dispose();
                errorMessage = "Could not retrieve audio session list.";
                return false;
            }

            scope = candidate;
            return true;
        }
        catch
        {
            candidate.Dispose();
            throw;
        }
    }

    private static bool TryOpenEndpointVolumeScope(int dataFlow, bool throwOnHr, out CoreAudioEndpointScope? scope, out string? errorMessage)
    {
        scope = null;
        errorMessage = null;
        var candidate = new CoreAudioEndpointScope();
        try
        {
            Type? type = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
            candidate.EnumeratorObj = type == null ? null : Activator.CreateInstance(type);
            if (candidate.EnumeratorObj is not IMMDeviceEnumerator enumerator)
            {
                candidate.Dispose();
                errorMessage = "Default audio device not found.";
                return false;
            }

            int hr = enumerator.GetDefaultAudioEndpoint(dataFlow, 1, out candidate.Device);
            if (throwOnHr) Marshal.ThrowExceptionForHR(hr);
            if (hr != 0 || candidate.Device == null)
            {
                candidate.Dispose();
                errorMessage = "Audio output is not connected.";
                return false;
            }

            Guid iid = IidAudioEndpointVolume;
            hr = candidate.Device.Activate(ref iid, 23, IntPtr.Zero, out candidate.VolumeObj);
            if (throwOnHr) Marshal.ThrowExceptionForHR(hr);
            if (hr != 0 || candidate.VolumeObj is not IAudioEndpointVolume endpointVolume)
            {
                candidate.Dispose();
                errorMessage = "Volume control is not supported.";
                return false;
            }

            candidate.EndpointVolume = endpointVolume;
            scope = candidate;
            return true;
        }
        catch
        {
            candidate.Dispose();
            throw;
        }
    }

    private static int ForEachPhysicalMonitor(Func<PHYSICAL_MONITOR, bool> visitor, CancellationToken token = default)
    {
        var monitors = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT rc, IntPtr data) =>
        {
            monitors.Add(hMon);
            return true;
        }, IntPtr.Zero);

        foreach (var hMonitor in monitors)
        {
            token.ThrowIfCancellationRequested();
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint numPhys) || numPhys == 0)
                continue;

            var physMonitors = new PHYSICAL_MONITOR[numPhys];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, numPhys, physMonitors))
                continue;

            try
            {
                foreach (var phys in physMonitors)
                {
                    token.ThrowIfCancellationRequested();
                    if (!visitor(phys))
                        return monitors.Count;
                }
            }
            finally
            {
                DestroyPhysicalMonitors(numPhys, physMonitors);
            }
        }

        return monitors.Count;
    }

    internal static string[] ListActiveAudioProcesses(int dataFlow = 0)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!TryOpenSessionScope(dataFlow, throwOnHr: false, out var scope, out _))
                return Array.Empty<string>();
            using (scope!)
            {
                for (int i = 0; i < scope!.Count; i++)
                {
                    if (scope.SessionEnum!.GetSession(i, out object sessionObj) != 0 || sessionObj == null)
                        continue;
                    scope.SessionObjects.Add(sessionObj);
                    if (sessionObj is IAudioSessionControl2 control2 && control2.GetProcessId(out uint pid) == 0 && pid != 0)
                    {
                        if (TryGetProcessName(pid) is { } procName)
                            names.Add(procName);
                    }
                }
                return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }
        catch { return Array.Empty<string>(); }
    }

    internal static bool TryReadMicEndpointVolume(out int percent)
    {
        percent = 50;
        try
        {
            percent = Math.Clamp(new RealAudioControl().GetMicVolume(), 0, 100);
            return true;
        }
        catch { return false; }
    }

    internal static bool TrySetMicEndpointVolume(int percent)
    {
        try
        {
            new RealAudioControl().SetMicVolume(Math.Clamp(percent, 0, 100));
            return true;
        }
        catch { return false; }
    }

    internal static bool TryReadAppVolume(string[] candidateProcessNames, out float scalarVolume, out string matchedProcess, int dataFlow = 0)
    {
        scalarVolume = 0f;
        matchedProcess = "";
        try
        {
            if (!TryOpenSessionScope(dataFlow, throwOnHr: true, out var scope, out _))
                return false;
            using (scope!)
            {
                for (int i = 0; i < scope!.Count; i++)
                {
                    Marshal.ThrowExceptionForHR(scope.SessionEnum!.GetSession(i, out object sessionObj));
                    if (sessionObj == null) continue;
                    scope.SessionObjects.Add(sessionObj);
                    if (sessionObj is IAudioSessionControl2 control2 && sessionObj is ISimpleAudioVolume vol)
                    {
                        Marshal.ThrowExceptionForHR(control2.GetProcessId(out uint pid));
                        string? procName = TryGetProcessName(pid);
                        if (procName != null && candidateProcessNames.Any(n => string.Equals(procName, n, StringComparison.OrdinalIgnoreCase)))
                        {
                            Marshal.ThrowExceptionForHR(vol.GetMasterVolume(out scalarVolume));
                            matchedProcess = procName;
                            return true;
                        }
                    }
                }
                return false;
            }
        }
        catch { return false; }
    }

    internal static float PerceptualPercentToScalar(double percent)
    {
        double p = Math.Clamp(percent, 0.0, 100.0) / 100.0;
        return (float)(p * p);
    }

    internal static double ScalarToPerceptualPercent(float scalar)
        => Math.Sqrt(Math.Clamp(scalar, 0f, 1f)) * 100.0;

    internal static AutomationActionResult ApplyAppVolumeToProcesses(string[] candidateProcessNames, int valueOrDelta, bool isRelativeDelta, CancellationToken token, int dataFlow = 0, bool usePerceptualCurve = false)
    {
        token.ThrowIfCancellationRequested();
        var matchingVolumes = new List<(ISimpleAudioVolume Vol, string Proc)>();
        if (!TryOpenSessionScope(dataFlow, throwOnHr: true, out var scope, out string? openError))
            return new AutomationActionResult(AutomationStatus.Failed, openError ?? "Could not retrieve audio session list.");
        using (scope!)
        {
            for (int i = 0; i < scope!.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                Marshal.ThrowExceptionForHR(scope.SessionEnum!.GetSession(i, out object sessionObj));
                if (sessionObj == null) continue;
                scope.SessionObjects.Add(sessionObj);
                if (sessionObj is IAudioSessionControl2 control2 && sessionObj is ISimpleAudioVolume volume)
                {
                    Marshal.ThrowExceptionForHR(control2.GetProcessId(out uint pid));
                    string? procName = TryGetProcessName(pid);
                    if (procName != null && candidateProcessNames.Any(n => string.Equals(procName, n, StringComparison.OrdinalIgnoreCase)))
                        matchingVolumes.Add((volume, procName));
                }
            }
            if (matchingVolumes.Count == 0)
                return new AutomationActionResult(AutomationStatus.Failed,
                    dataFlow == 1
                        ? "Application has no active microphone session (only works for apps with a separate input session)."
                        : "Application has no active audio session (appears once audio starts playing).");

            Guid context = Guid.Empty;
            float lastRead = 0f;
            foreach (var (vol, _) in matchingVolumes)
            {
                float nextScalar;
                if (usePerceptualCurve)
                {
                    if (isRelativeDelta)
                    {
                        Marshal.ThrowExceptionForHR(vol.GetMasterVolume(out float cur));
                        double curPct = ScalarToPerceptualPercent(cur);
                        nextScalar = PerceptualPercentToScalar(curPct + valueOrDelta);
                    }
                    else
                    {
                        nextScalar = PerceptualPercentToScalar(valueOrDelta);
                    }
                }
                else if (isRelativeDelta)
                {
                    Marshal.ThrowExceptionForHR(vol.GetMasterVolume(out float cur));
                    nextScalar = Math.Clamp(cur + valueOrDelta / 100f, 0f, 1f);
                }
                else
                {
                    nextScalar = Math.Clamp(valueOrDelta, 0, 100) / 100f;
                }
                Marshal.ThrowExceptionForHR(vol.SetMasterVolume(nextScalar, ref context));
                Marshal.ThrowExceptionForHR(vol.GetMasterVolume(out lastRead));
            }
            int readPct = usePerceptualCurve
                ? (int)Math.Round(ScalarToPerceptualPercent(lastRead))
                : (int)Math.Round(lastRead * 100f);
            return new AutomationActionResult(AutomationStatus.Verified, $"Application volume set to {readPct}% (verified).", Sent: true);
        }
    }

    private static AutomationActionResult ExecuteAppAudio(string commandId, string app, int level, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string targetProcess = app.Trim();
        if (targetProcess.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            targetProcess = targetProcess[..^4];

        var matchingVolumes = new List<ISimpleAudioVolume>();
        if (!TryOpenSessionScope(dataFlow: 0, throwOnHr: true, out var scope, out string? openError))
            return new AutomationActionResult(AutomationStatus.Failed, openError ?? "Could not retrieve audio session list.");

        using (scope!)
        {
            for (int i = 0; i < scope!.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                Marshal.ThrowExceptionForHR(scope.SessionEnum!.GetSession(i, out object sessionObj));
                if (sessionObj == null) continue;
                scope.SessionObjects.Add(sessionObj);

                if (sessionObj is IAudioSessionControl2 control2 && sessionObj is ISimpleAudioVolume volume)
                {
                    Marshal.ThrowExceptionForHR(control2.GetProcessId(out uint pid));
                    string? procName = TryGetProcessName(pid);
                    if (procName != null && string.Equals(procName, targetProcess, StringComparison.OrdinalIgnoreCase))
                        matchingVolumes.Add(volume);
                }
            }

            if (matchingVolumes.Count == 0)
                return new AutomationActionResult(AutomationStatus.Failed, "Application has no active audio session (appears once audio starts playing).");

            Guid context = Guid.Empty;
            if (commandId == "audio.setAppVolume")
            {
                float targetScalar = Math.Clamp(level, 0, 100) / 100f;
                float lastRead = 0f;
                foreach (var vol in matchingVolumes)
                {
                    Marshal.ThrowExceptionForHR(vol.SetMasterVolume(targetScalar, ref context));
                    Marshal.ThrowExceptionForHR(vol.GetMasterVolume(out lastRead));
                }
                int readPct = (int)Math.Round(lastRead * 100f);
                return new AutomationActionResult(AutomationStatus.Verified, $"Application volume set to {readPct}% (verified).", Sent: true);
            }
            else // audio.toggleAppMute
            {
                bool anyMuted = false;
                foreach (var vol in matchingVolumes)
                {
                    Marshal.ThrowExceptionForHR(vol.GetMute(out bool m));
                    Marshal.ThrowExceptionForHR(vol.SetMute(!m, ref context));
                    Marshal.ThrowExceptionForHR(vol.GetMute(out anyMuted));
                }
                return new AutomationActionResult(AutomationStatus.Verified, anyMuted ? "Application muted (verified)." : "Application unmuted (verified).", Sent: true);
            }
        }
    }

    private static AutomationActionResult ExecuteSystemAudio(string commandId, int level, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!TryOpenEndpointVolumeScope(dataFlow: 0, throwOnHr: true, out var scope, out string? openError))
            return new AutomationActionResult(AutomationStatus.Failed, openError ?? "Volume control is not supported.");

        using (scope!)
        {
            var endpointVolume = scope!.EndpointVolume!;
            Guid context = Guid.Empty;
            if (commandId == "audio.setSystemVolume")
            {
                Marshal.ThrowExceptionForHR(endpointVolume.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 100) / 100f, ref context));
                Marshal.ThrowExceptionForHR(endpointVolume.GetMasterVolumeLevelScalar(out float actualScalar));
                int actualPct = (int)Math.Round(actualScalar * 100f);
                return new AutomationActionResult(AutomationStatus.Verified, $"Sistem sesi %{actualPct} (geri okundu).", Sent: true);
            }
            else // audio.toggleSystemMute
            {
                Marshal.ThrowExceptionForHR(endpointVolume.GetMute(out bool isMuted));
                Marshal.ThrowExceptionForHR(endpointVolume.SetMute(!isMuted, ref context));
                Marshal.ThrowExceptionForHR(endpointVolume.GetMute(out bool afterMuted));
                return new AutomationActionResult(AutomationStatus.Verified, afterMuted ? "System muted (verified)." : "System unmuted (verified).", Sent: true);
            }
        }
    }

    // Durum saklama/geri getirme için: ilk DDC/CI destekleyen harici monitörün parlaklığı (yüzde); yoksa hata.
    internal static int ReadExternalBrightness()
    {
        int? found = null;
        ForEachPhysicalMonitor(phys =>
        {
            if (GetMonitorBrightness(phys.hPhysicalMonitor, out uint min, out uint cur, out uint max))
            {
                found = max > min ? (int)Math.Round((double)(cur - min) * 100.0 / (max - min)) : (int)cur;
                return false;
            }
            return true;
        });
        if (found.HasValue) return found.Value;
        throw new InvalidOperationException("Could not read external monitor brightness.");
    }

    internal static AutomationActionResult SetExternalBrightnessForState(int level) => SetExternalBrightness(level, CancellationToken.None);

    private static AutomationActionResult SetExternalBrightness(int level, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int adjustedCount = 0;
        int lastPct = -1;

        ForEachPhysicalMonitor(phys =>
        {
            if (GetMonitorBrightness(phys.hPhysicalMonitor, out uint min, out uint cur, out uint max) && max > min)
            {
                uint target = (uint)(min + (max - min) * (Math.Clamp(level, 0, 100) / 100.0));
                if (SetMonitorBrightness(phys.hPhysicalMonitor, target))
                {
                    if (GetMonitorBrightness(phys.hPhysicalMonitor, out uint rMin, out uint rCur, out uint rMax))
                        lastPct = rMax > rMin ? (int)Math.Round((double)(rCur - rMin) * 100.0 / (rMax - rMin)) : (int)rCur;
                    else
                        lastPct = level;
                    adjustedCount++;
                }
            }
            return true;
        }, token);

        if (adjustedCount > 0)
        {
            return new AutomationActionResult(AutomationStatus.Verified, $"Brightness set to {(lastPct >= 0 ? lastPct : level)}% on {adjustedCount} external monitor(s) (verified).", Sent: true);
        }

        return new AutomationActionResult(AutomationStatus.Failed, "No DDC/CI-compatible external monitor found (use edge slider brightness for built-in panel).");
    }

    internal static int RunProbe()
    {
        Console.WriteLine("=== System Probe (--system-probe) ===");

        // 1. GSMTC Oturumları
        try
        {
            var manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().GetAwaiter().GetResult();
            if (manager != null)
            {
                var sessions = manager.GetSessions();
                Console.WriteLine($"[GSMTC Media] Total Sessions: {sessions.Count}");
                int idx = 1;
                foreach (var session in sessions)
                {
                    // GİZLİLİK: Başlık veya sanatçı bilgisi ASLA yazılmaz!
                    Console.WriteLine($"  Oturum {idx++}: SourceAppUserModelId = {session.SourceAppUserModelId}");
                }
            }
            else
            {
                Console.WriteLine("[GSMTC Media] Could not acquire session manager.");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[GSMTC Medya] Hata: {ex.Message}");
        }

        // 2. Ses Aygıtı & Oturumları
        try
        {
            if (TryOpenEndpointVolumeScope(dataFlow: 0, throwOnHr: false, out var epScope, out _))
            {
                using (epScope!)
                {
                    var endpointVolume = epScope!.EndpointVolume!;
                    endpointVolume.GetMasterVolumeLevelScalar(out float sysScalar);
                    endpointVolume.GetMute(out bool sysMute);
                    Console.WriteLine($"[System Audio] Level: {(int)Math.Round(sysScalar * 100f)}%, Muted: {(sysMute ? "Yes" : "No")}");
                }
            }

            if (TryOpenSessionScope(dataFlow: 0, throwOnHr: false, out var sessScope, out _))
            {
                using (sessScope!)
                {
                    Console.WriteLine($"[Audio Sessions] Total Sessions: {sessScope!.Count}");
                    for (int i = 0; i < sessScope.Count; i++)
                    {
                        if (sessScope.SessionEnum!.GetSession(i, out object session) == 0 && session != null)
                        {
                            sessScope.SessionObjects.Add(session);
                            if (session is IAudioSessionControl2 ctrl2)
                            {
                                ctrl2.GetProcessId(out uint pid);
                                string procName = "<Bilinmiyor>";
                                if (pid != 0)
                                {
                                    procName = TryGetProcessName(pid) ?? "<Bilinmiyor>";
                                }
                                else
                                {
                                    ctrl2.IsSystemSoundsSession();
                                    procName = "<Sistem Sesleri>";
                                }
                                Console.WriteLine($"  Audio Session {i + 1}: PID = {pid}, Process = {procName}");
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Audio Probe] Error: {ex.Message}");
        }

        // 3. Harici Monitörler (DDC/CI)
        try
        {
            int ddcMonitors = 0;
            int monitorCount = ForEachPhysicalMonitor(phys =>
            {
                if (GetMonitorBrightness(phys.hPhysicalMonitor, out uint min, out uint cur, out uint max))
                {
                    ddcMonitors++;
                    int pct = max > min ? (int)Math.Round((double)(cur - min) * 100.0 / (max - min)) : (int)cur;
                    Console.WriteLine($"  DDC/CI External Monitor: Desc = \"{phys.szPhysicalMonitorDescription}\", Brightness = {pct}% (Current: {cur}, Min: {min}, Max: {max})");
                }
                return true;
            });
            Console.WriteLine($"[Display Monitors] Detected HMONITOR Count: {monitorCount}");
            Console.WriteLine($"[External Monitors] DDC/CI-Supported Count: {ddcMonitors}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Monitor Probe] Error: {ex.Message}");
        }

        return 0;
    }

    #region Private Nested COM Interfaces & P/Invoke Definitions

    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        // IAudioSessionManager methods
        [PreserveSig] int GetAudioSessionControl(ref Guid AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
        [PreserveSig] int GetSimpleAudioVolume(ref Guid AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);

        // IAudioSessionManager2 methods
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        [PreserveSig] int RegisterSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionID, IntPtr duckNotification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int SessionCount);
        [PreserveSig] int GetSession(int SessionIndex, [MarshalAs(UnmanagedType.IUnknown)] out object Session);
    }

    [ComImport]
    [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl methods (9 methods)
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);

        // IAudioSessionControl2 methods (5 methods)
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport]
    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevelNorm, ref Guid EventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevelNorm);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
    private const byte VK_MEDIA_PREV_TRACK = 0xB1;
    private const byte VK_MEDIA_STOP = 0xB2;
    private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

    #endregion
}
