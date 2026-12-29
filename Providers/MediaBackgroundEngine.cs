using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Media;
using Windows.Media.Control;

namespace CustomTouchpad;

/// <summary>
/// GSMTC AUMID ve CoreAudio süreç adlarını normalize eden medya hedef eşleştiricisi.
/// Spotify Store/Win32, YouTube Music PWA (Chrome/Edge) ve tarayıcı oturumlarını tek anahtarda birleştirir.
/// </summary>
internal static class KnownMediaAppMatcher
{
    private static readonly string[] KnownMusicTokens =
    {
        "spotify", "applemusic", "ytmusic", "youtubemusic", "cinhimbnkkae", // YouTube Music Chrome PWA id prefix
        "tidal", "vlc", "foobar2000", "musicbee", "aimp", "deezer", "soundcloud", "itunes", "winamp"
    };

    internal static bool IsAutoTarget(string? target)
        => string.IsNullOrWhiteSpace(target)
        || string.Equals(target.Trim(), "auto_active", StringComparison.OrdinalIgnoreCase)
        || string.Equals(target.Trim(), "auto", StringComparison.OrdinalIgnoreCase);

    internal static bool IsKnownMusicApp(string? appIdOrProcess)
    {
        if (string.IsNullOrWhiteSpace(appIdOrProcess)) return false;
        string s = appIdOrProcess.Trim();
        for (int i = 0; i < KnownMusicTokens.Length; i++)
            if (s.Contains(KnownMusicTokens[i], StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    internal static bool MatchesGsmtcApp(string? targetKey, string? sourceAppUserModelId)
    {
        if (IsAutoTarget(targetKey)) return true;
        if (string.IsNullOrWhiteSpace(sourceAppUserModelId)) return false;
        string t = targetKey!.Trim().ToLowerInvariant();
        string a = sourceAppUserModelId.Trim();

        return t switch
        {
            "spotify" => a.Contains("spotify", StringComparison.OrdinalIgnoreCase),
            "ytmusic_pwa" or "ytmusic" => a.Contains("cinhimbnkkae", StringComparison.OrdinalIgnoreCase)
                || a.Contains("ytmusic", StringComparison.OrdinalIgnoreCase)
                || a.Contains("youtubemusic", StringComparison.OrdinalIgnoreCase)
                || a.Contains("chrome", StringComparison.OrdinalIgnoreCase)
                || a.Contains("msedge", StringComparison.OrdinalIgnoreCase),
            "browser" => a.Contains("chrome", StringComparison.OrdinalIgnoreCase)
                || a.Contains("msedge", StringComparison.OrdinalIgnoreCase)
                || a.Contains("firefox", StringComparison.OrdinalIgnoreCase)
                || a.Contains("brave", StringComparison.OrdinalIgnoreCase)
                || a.Contains("opera", StringComparison.OrdinalIgnoreCase)
                || a.Contains("vivaldi", StringComparison.OrdinalIgnoreCase),
            "apple_music" or "applemusic" => a.Contains("applemusic", StringComparison.OrdinalIgnoreCase)
                || a.Contains("itunes", StringComparison.OrdinalIgnoreCase),
            "vlc" => a.Contains("vlc", StringComparison.OrdinalIgnoreCase),
            _ => a.Contains(t, StringComparison.OrdinalIgnoreCase)
        };
    }

    internal static string[] ResolveCoreAudioProcessNames(string? targetKey, string? resolvedGsmtcAppId = null)
    {
        string key = IsAutoTarget(targetKey)
            ? InferCanonicalKey(resolvedGsmtcAppId)
            : targetKey!.Trim().ToLowerInvariant();

        if (key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            key = key[..^4];

        return key switch
        {
            "" => new[] { "Spotify", "chrome", "msedge", "firefox", "vlc", "AppleMusic" },
            "spotify" => new[] { "Spotify" },
            "ytmusic_pwa" or "ytmusic" => new[] { "chrome", "msedge", "brave" },
            "browser" => new[] { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi" },
            "apple_music" or "applemusic" => new[] { "AppleMusic", "iTunes" },
            "vlc" => new[] { "vlc" },
            "discord" => new[] { "Discord" },
            "teams" => new[] { "ms-teams", "Teams" },
            _ => new[] { key }
        };
    }

    internal static string InferCanonicalKey(string? sourceAppUserModelId)
    {
        if (string.IsNullOrWhiteSpace(sourceAppUserModelId)) return "";
        string a = sourceAppUserModelId.Trim();
        if (a.Contains("spotify", StringComparison.OrdinalIgnoreCase)) return "spotify";
        if (a.Contains("cinhimbnkkae", StringComparison.OrdinalIgnoreCase) || a.Contains("ytmusic", StringComparison.OrdinalIgnoreCase)) return "ytmusic_pwa";
        if (a.Contains("applemusic", StringComparison.OrdinalIgnoreCase)) return "apple_music";
        if (a.Contains("vlc", StringComparison.OrdinalIgnoreCase)) return "vlc";
        if (a.Contains("chrome", StringComparison.OrdinalIgnoreCase)) return "chrome";
        if (a.Contains("msedge", StringComparison.OrdinalIgnoreCase)) return "msedge";
        if (a.Contains("firefox", StringComparison.OrdinalIgnoreCase)) return "firefox";
        if (a.Contains("brave", StringComparison.OrdinalIgnoreCase)) return "brave";
        int bang = a.IndexOf('!');
        string basePart = bang > 0 ? a[(bang + 1)..] : a;
        if (basePart.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) basePart = basePart[..^4];
        return basePart.Trim().ToLowerInvariant();
    }
}

/// <summary>
/// Skorlamalı GSMTC oturum seçici + uyku/hazırda bekletme sonrası dayanıklı oturum yöneticisi.
/// GetCurrentSession() yerine Playing+Music, bilinen müzik uygulamaları ve MRU puanlaması kullanır.
/// </summary>
internal static class MediaSessionResolver
{
    private static readonly object Sync = new();
    private static GlobalSystemMediaTransportControlsSessionManager? _cachedManager;
    private static string _lastPlayingMusicAppId = "";
    private static bool _powerHooked;

    internal static int ScoreSession(string? appId, bool isPlaying, bool isMusicType, bool isMru)
    {
        int score = 0;
        if (isPlaying && isMusicType) score += 50;
        else if (isPlaying) score += 30;
        if (KnownMediaAppMatcher.IsKnownMusicApp(appId)) score += 20;
        if (isMru && !isPlaying) score += 15;
        return score;
    }

    internal static TimeSpan ComputeSeekTarget(
        TimeSpan timelinePosition,
        TimeSpan startTime,
        TimeSpan endTime,
        DateTimeOffset lastUpdatedUtc,
        DateTimeOffset nowUtc,
        bool isPlaying,
        TimeSpan delta)
    {
        TimeSpan elapsed = isPlaying && lastUpdatedUtc > DateTimeOffset.MinValue && nowUtc > lastUpdatedUtc
            ? nowUtc - lastUpdatedUtc
            : TimeSpan.Zero;
        if (elapsed > TimeSpan.FromHours(12)) elapsed = TimeSpan.Zero;

        long rawTicks = (timelinePosition + elapsed + delta).Ticks;
        long minTicks = startTime.Ticks;
        long maxTicks = endTime.Ticks > minTicks ? endTime.Ticks : Math.Max(minTicks, rawTicks);
        return TimeSpan.FromTicks(Math.Clamp(rawTicks, minTicks, maxTicks));
    }

    private static void EnsurePowerHook()
    {
        lock (Sync)
        {
            if (_powerHooked) return;
            _powerHooked = true;
            try
            {
                SystemEvents.PowerModeChanged += (_, e) =>
                {
                    if (e.Mode == PowerModes.Resume)
                    {
                        lock (Sync) _cachedManager = null;
                    }
                };
            }
            catch { }
        }
    }

    internal static void InvalidateManager()
    {
        lock (Sync) _cachedManager = null;
    }

    internal static async Task<GlobalSystemMediaTransportControlsSessionManager?> GetManagerAsync(CancellationToken token, bool forceRefresh = false)
    {
        EnsurePowerHook();
        if (!forceRefresh)
        {
            lock (Sync)
            {
                if (_cachedManager != null) return _cachedManager;
            }
        }
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(token).ConfigureAwait(false);
            lock (Sync) _cachedManager = mgr;
            return mgr;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    internal static bool TryHasPlayingSessionForProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        GlobalSystemMediaTransportControlsSessionManager? mgr;
        lock (Sync) mgr = _cachedManager;
        if (mgr == null)
        {
            _ = Task.Run(() => GetManagerAsync(CancellationToken.None));
            return false;
        }
        try
        {
            var sessions = mgr.GetSessions();
            if (sessions == null || sessions.Count == 0) return false;
            foreach (var s in sessions)
            {
                string appId = s.SourceAppUserModelId ?? "";
                if (!KnownMediaAppMatcher.MatchesGsmtcApp(processName, appId)) continue;
                var info = s.GetPlaybackInfo();
                if (info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    return true;
            }
        }
        catch (COMException) { InvalidateManager(); }
        catch { }
        return false;
    }

    internal static async Task<GlobalSystemMediaTransportControlsSession?> ResolveAsync(string? targetApp, CancellationToken token)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var mgr = await GetManagerAsync(token, forceRefresh: attempt > 0).ConfigureAwait(false);
            if (mgr == null) return null;
            try
            {
                var sessions = mgr.GetSessions();
                if (sessions == null || sessions.Count == 0)
                    return KnownMediaAppMatcher.IsAutoTarget(targetApp) ? mgr.GetCurrentSession() : null;

                string mru;
                lock (Sync) mru = _lastPlayingMusicAppId;

                GlobalSystemMediaTransportControlsSession? best = null;
                int bestScore = int.MinValue;
                foreach (var s in sessions)
                {
                    token.ThrowIfCancellationRequested();
                    string appId = s.SourceAppUserModelId ?? "";
                    if (!KnownMediaAppMatcher.MatchesGsmtcApp(targetApp, appId)) continue;

                    var info = s.GetPlaybackInfo();
                    bool playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    bool isMusic = info?.PlaybackType == MediaPlaybackType.Music;
                    bool isMru = mru.Length > 0 && string.Equals(mru, appId, StringComparison.OrdinalIgnoreCase);

                    if (playing && (isMusic || KnownMediaAppMatcher.IsKnownMusicApp(appId)))
                    {
                        lock (Sync) _lastPlayingMusicAppId = appId;
                    }

                    int score = ScoreSession(appId, playing, isMusic, isMru);
                    if (best == null || score > bestScore)
                    {
                        best = s;
                        bestScore = score;
                    }
                }
                return best;
            }
            catch (COMException) when (attempt == 0)
            {
                InvalidateManager();
            }
        }
        return null;
    }
}

/// <summary>
/// Güvenli Anlık Kısma (Audio Ducking) durumu.
/// Kullanıcı ducking sırasında sesi elle değiştirdiyse geri yükleme sırasında sesi patlatmaz (±0.03 eşiği).
/// </summary>
internal sealed class SafeAudioDuckingStore
{
    internal readonly record struct DuckEntry(float OriginalVolume, float TargetDuckVolume);
    internal readonly record struct RestoreDecision(bool ShouldRestore, float VolumeToSet, bool ClearedManualOverride);

    private readonly ConcurrentDictionary<string, DuckEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    internal bool IsDucked(string key) => _entries.ContainsKey(key);

    internal void SaveDuck(string key, float originalVolume, float targetDuckVolume)
    {
        _entries[key] = new DuckEntry(Math.Clamp(originalVolume, 0f, 1f), Math.Clamp(targetDuckVolume, 0f, 1f));
    }

    internal RestoreDecision DecideRestore(string key, float currentVolume)
    {
        if (!_entries.TryRemove(key, out var entry))
            return new RestoreDecision(false, currentVolume, false);

        if (Math.Abs(currentVolume - entry.TargetDuckVolume) <= 0.035f)
            return new RestoreDecision(true, entry.OriginalVolume, false);

        // Kullanıcı manuel ses değişikliği yaptı; sesi patlatma, yalnızca duck durumunu temizle.
        return new RestoreDecision(false, currentVolume, true);
    }

    internal void Clear() => _entries.Clear();
}

/// <summary>
/// Hazır Taslak Makrolar için odak çalmayan arka plan medya ve ses komutları (Dilim T1).
/// Mevcut MediaSystemProvider (9 komut) sözleşmesini kırmadan ayrı sağlayıcı olarak kaydedilir.
/// </summary>
internal sealed class BlueprintMediaProvider : ISystemCommandProvider
{
    internal static readonly SafeAudioDuckingStore DuckingStore = new();

    public IReadOnlyList<SystemCommandInfo> Commands { get; } = new List<SystemCommandInfo>
    {
        new(
            "media.seek",
            "Audio & Media",
            "Seek forward / back",
            "Seeks the active media session forward or back by the given seconds.",
            new[]
            {
                new SystemCommandParam("seconds", "Seconds (e.g. 10 or -10)", "int", true, null, -300, 300),
                new SystemCommandParam("app", "Target app (blank for auto)", "text", false)
            }
        ),
        new(
            "media.nowPlaying",
            "Audio & Media",
            "Now playing",
            "Reads the active track title and artist for on-screen display.",
            new[]
            {
                new SystemCommandParam("app", "Target app (blank for auto)", "text", false)
            }
        ),
        new(
            "audio.duckApp",
            "Audio & Media",
            "Duck app volume",
            "Temporarily lowers the target app's volume; run again to restore.",
            new[]
            {
                new SystemCommandParam("app", "Target app (auto_active, spotify, browser...)", "text", false),
                new SystemCommandParam("level", "Duck level % (0–50)", "int", false, null, 0, 50)
            }
        ),
        new(
            "audio.adjustAppVolume",
            "Audio & Media",
            "Adjust app volume (+/-)",
            "Raises or lowers the target app's volume relative to its current level.",
            new[]
            {
                new SystemCommandParam("app", "Target app (auto_active, spotify, browser...)", "text", false),
                new SystemCommandParam("delta", "Change % (e.g. 5 or -5)", "int", true, null, -50, 50)
            }
        ),
        new(
            "media.likeSpotify",
            "Audio & Media",
            "Like Spotify track (brief focus)",
            "Briefly focuses Spotify, sends Alt+Shift+B, and restores focus (skipped in fullscreen games).",
            Array.Empty<SystemCommandParam>()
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
                string? app = call.Args != null && call.Args.TryGetValue("app", out var a) ? a?.Trim() : null;
                switch (call.Id)
                {
                    case "media.seek":
                    {
                        if (call.Args == null || !call.Args.TryGetValue("seconds", out var secStr)
                            || !int.TryParse(secStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds))
                            return new AutomationActionResult(AutomationStatus.Failed, "Invalid seek duration.");
                        return await ExecuteSeekAsync(app, seconds, token).ConfigureAwait(false);
                    }
                    case "media.nowPlaying":
                        return await ExecuteNowPlayingAsync(app, token).ConfigureAwait(false);
                    case "audio.duckApp":
                    {
                        int level = 15;
                        if (call.Args != null && call.Args.TryGetValue("level", out var lvlStr)
                            && int.TryParse(lvlStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                            level = Math.Clamp(parsed, 0, 50);
                        return await ExecuteDuckAppAsync(app, level, token).ConfigureAwait(false);
                    }
                    case "audio.adjustAppVolume":
                    {
                        if (call.Args == null || !call.Args.TryGetValue("delta", out var dStr)
                            || !int.TryParse(dStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delta))
                            return new AutomationActionResult(AutomationStatus.Failed, "Invalid volume delta value.");
                        return await ExecuteAdjustAppVolumeAsync(app, delta, token).ConfigureAwait(false);
                    }
                    case "media.likeSpotify":
                        return ExecuteLikeSpotify(token);
                    default:
                        return new AutomationActionResult(AutomationStatus.Unsupported, $"Desteklenmeyen komut: {call.Id}");
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new AutomationActionResult(AutomationStatus.Failed, "Media command failed: " + ex.Message);
        }
    }

    internal static Task<AutomationActionResult> TrySeekForProcessAsync(string? processName, int seconds, CancellationToken token)
        => ExecuteSeekAsync(processName, seconds, token);

    private static async Task<AutomationActionResult> ExecuteSeekAsync(string? app, int seconds, CancellationToken token)
    {
        var session = await MediaSessionResolver.ResolveAsync(app, token).ConfigureAwait(false);
        if (session == null)
            return new AutomationActionResult(AutomationStatus.Failed, "No active media session found.");

        var info = session.GetPlaybackInfo();
        if (info?.Controls?.IsPlaybackPositionEnabled != true)
            return new AutomationActionResult(AutomationStatus.Failed, "Bu uygulama sarma desteklemiyor.");

        var timeline = session.GetTimelineProperties();
        bool playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        var target = MediaSessionResolver.ComputeSeekTarget(
            timeline.Position, timeline.StartTime, timeline.EndTime,
            timeline.LastUpdatedTime, DateTimeOffset.UtcNow, playing, TimeSpan.FromSeconds(seconds));

        bool ok = await session.TryChangePlaybackPositionAsync(target.Ticks).AsTask(token).ConfigureAwait(false);
        return ok
            ? new AutomationActionResult(AutomationStatus.Verified, seconds >= 0 ? $"Seeked forward +{seconds}s." : $"Seeked backward {seconds}s.", Sent: true)
            : new AutomationActionResult(AutomationStatus.Failed, "Bu uygulama sarma komutunu kabul etmedi.");
    }

    private static async Task<AutomationActionResult> ExecuteNowPlayingAsync(string? app, CancellationToken token)
    {
        var session = await MediaSessionResolver.ResolveAsync(app, token).ConfigureAwait(false);
        if (session == null)
            return new AutomationActionResult(AutomationStatus.Failed, "No currently playing media found.");

        var props = await session.TryGetMediaPropertiesAsync().AsTask(token).ConfigureAwait(false);
        string title = props?.Title?.Trim() ?? "";
        string artist = props?.Artist?.Trim() ?? "";
        string label = title.Length > 0 && artist.Length > 0
            ? $"{artist} — {title}"
            : title.Length > 0 ? title : KnownMediaAppMatcher.InferCanonicalKey(session.SourceAppUserModelId);
        if (string.IsNullOrWhiteSpace(label)) label = "Aktif Medya";
        return new AutomationActionResult(AutomationStatus.Verified, label, Sent: true);
    }

    private static async Task<AutomationActionResult> ExecuteDuckAppAsync(string? app, int duckPercent, CancellationToken token)
    {
        var session = await MediaSessionResolver.ResolveAsync(app, token).ConfigureAwait(false);
        string[] procNames = KnownMediaAppMatcher.ResolveCoreAudioProcessNames(app, session?.SourceAppUserModelId);
        string duckKey = KnownMediaAppMatcher.IsAutoTarget(app)
            ? (procNames.Length > 0 ? procNames[0] : "auto_active")
            : app!.Trim().ToLowerInvariant();

        if (!MediaSystemProvider.TryReadAppVolume(procNames, out float currentScalar, out string matchedProc))
            return new AutomationActionResult(AutomationStatus.Failed, "No active media audio session found.");

        if (DuckingStore.IsDucked(duckKey))
        {
            var decision = DuckingStore.DecideRestore(duckKey, currentScalar);
            if (!decision.ShouldRestore)
                return new AutomationActionResult(AutomationStatus.Verified, "Volume preserved because it was changed manually (ducking state cleared).", Sent: true);
            int restorePct = (int)Math.Round(decision.VolumeToSet * 100f);
            return MediaSystemProvider.ApplyAppVolumeToProcesses(new[] { matchedProc }, restorePct, isRelativeDelta: false, token);
        }

        float targetScalar = Math.Clamp(duckPercent, 0, 50) / 100f;
        DuckingStore.SaveDuck(duckKey, currentScalar, targetScalar);
        var res = MediaSystemProvider.ApplyAppVolumeToProcesses(new[] { matchedProc }, duckPercent, isRelativeDelta: false, token);
        return res.Status == AutomationStatus.Verified
            ? new AutomationActionResult(AutomationStatus.Verified, $"{matchedProc} volume ducked to {duckPercent}%.", Sent: true)
            : res;
    }

    private static async Task<AutomationActionResult> ExecuteAdjustAppVolumeAsync(string? app, int delta, CancellationToken token)
    {
        var session = await MediaSessionResolver.ResolveAsync(app, token).ConfigureAwait(false);
        string[] procNames = KnownMediaAppMatcher.ResolveCoreAudioProcessNames(app, session?.SourceAppUserModelId);
        return MediaSystemProvider.ApplyAppVolumeToProcesses(procNames, delta, isRelativeDelta: true, token);
    }

    private static AutomationActionResult ExecuteLikeSpotify(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Tam ekran oyun koruması: oyunu Alt+Tab ile aşağı indirme
        IntPtr prevFg = Win32SharedNative.GetForegroundWindow();
        if (prevFg != IntPtr.Zero && IsFullscreenWindow(prevFg))
            return new AutomationActionResult(AutomationStatus.Failed, "Skipped focus-switching like while a fullscreen game is active.");

        var spotifyProcs = Process.GetProcessesByName("Spotify");
        IntPtr spotifyHwnd = IntPtr.Zero;
        foreach (var p in spotifyProcs)
        {
            try { if (p.MainWindowHandle != IntPtr.Zero) { spotifyHwnd = p.MainWindowHandle; break; } }
            finally { p.Dispose(); }
        }
        if (spotifyHwnd == IntPtr.Zero)
            return new AutomationActionResult(AutomationStatus.Failed, "Spotify window is not open (in tray or closed).");

        bool wasMinimized = IsIconic(spotifyHwnd);
        try
        {
            if (wasMinimized) ShowWindow(spotifyHwnd, 9);
            SetForegroundWindow(spotifyHwnd);
            for (int i = 0; i < 8 && Win32SharedNative.GetForegroundWindow() != spotifyHwnd; i++)
                if (token.WaitHandle.WaitOne(20)) token.ThrowIfCancellationRequested();

            if (Win32SharedNative.GetForegroundWindow() != spotifyHwnd)
                return new AutomationActionResult(AutomationStatus.Failed, "Could not bring Spotify window to the front.");

            // Spotify Desktop yerleşik kısayolu: Alt+Shift+B (Beğenilen Şarkılara Ekle/Çıkar)
            keybd_event(0x12, 0, 0, UIntPtr.Zero); // Alt down
            keybd_event(0x10, 0, 0, UIntPtr.Zero); // Shift down
            keybd_event((byte)'B', 0, 0, UIntPtr.Zero);
            keybd_event((byte)'B', 0, 2, UIntPtr.Zero);
            keybd_event(0x10, 0, 2, UIntPtr.Zero);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            token.WaitHandle.WaitOne(40);
        }
        finally
        {
            if (wasMinimized) ShowWindow(spotifyHwnd, 6);
            if (prevFg != IntPtr.Zero && prevFg != spotifyHwnd && IsWindow(prevFg))
                SetForegroundWindow(prevFg);
        }
        return new AutomationActionResult(AutomationStatus.Dispatched, "Spotify track liked and focus restored.", Sent: true);
    }

    private static bool IsFullscreenWindow(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var r)) return false;
        var screen = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
        return r.Left <= screen.Left && r.Top <= screen.Top && r.Right >= screen.Right && r.Bottom >= screen.Bottom
            && (GetWindowLong(hwnd, -16) & 0x00C00000) == 0; // WS_CAPTION yok
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
