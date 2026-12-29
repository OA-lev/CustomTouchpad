using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace CustomTouchpad;

internal sealed class OsSystemProvider : ISystemCommandProvider
{
    private static readonly object KeepAwakeLock = new();
    private static bool _isKeepAwakeActive;
    private static ManualResetEventSlim? _keepAwakeStopEvent;
    private static Thread? _keepAwakeThread;

    internal static readonly IReadOnlyDictionary<string, string> SettingsPages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["ana"] = "ms-settings:",
        ["ekran"] = "ms-settings:display",
        ["gecemodu"] = "ms-settings:nightlight",
        ["ses"] = "ms-settings:sound",
        ["bluetooth"] = "ms-settings:bluetooth",
        ["wifi"] = "ms-settings:network-wifi",
        ["pil"] = "ms-settings:batterysaver",
        ["guc"] = "ms-settings:powersleep",
        ["bildirimler"] = "ms-settings:notifications",
        ["odak"] = "ms-settings:focus",
        ["kisisellestirme"] = "ms-settings:personalization",
        ["uygulamalar"] = "ms-settings:appsfeatures",
        ["guncelleme"] = "ms-settings:windowsupdate",
        ["depolama"] = "ms-settings:storagesense"
    };

    internal static readonly IReadOnlyDictionary<string, string> FolderPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["indirilenler"] = "shell:Downloads",
        ["belgeler"] = "shell:Personal",
        ["resimler"] = "shell:My Pictures",
        ["masaustu"] = "shell:Desktop",
        ["geridonusum"] = "shell:RecycleBinFolder",
        ["baslangic"] = "shell:Startup",
        ["ekrangoruntuleri"] = "shell:Screenshots"
    };

    internal static readonly IReadOnlyDictionary<string, string> ShortcutKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["hizliayarlar"] = "Win+A",
        ["bildirimler"] = "Win+N",
        ["pano"] = "Win+V",
        ["masaustu"] = "Win+D",
        ["gorevgorunumu"] = "Win+Tab",
        ["sonrakimasaustu"] = "Ctrl+Win+Right",
        ["oncekimasaustu"] = "Ctrl+Win+Left",
        ["yenimasaustu"] = "Ctrl+Win+D",
        ["masaustunukapat"] = "Ctrl+Win+F4",
        ["ekranalintisi"] = "Win+Shift+S",
        ["dosyagezgini"] = "Win+E",
        ["dikte"] = "Win+H",
        ["emoji"] = "Win+.",
        ["calistir"] = "Win+R",
        ["ayarlar"] = "Win+I",
        ["arama"] = "Win+S",
        ["kucult"] = "Win+M",
        ["sescikisi"] = "Win+Ctrl+V",
        ["yayinla"] = "Win+K",
        ["monitoreatsol"] = "Win+Shift+Left",
        ["monitoreatsag"] = "Win+Shift+Right",
        ["yaslasol"] = "Win+Left",
        ["yaslasag"] = "Win+Right"
    };

    private static readonly SystemCommandInfo[] CommandList = new SystemCommandInfo[]
    {
        new(
            "system.lock",
            "System & Power",
            "Lock PC",
            "Locks the Windows session.",
            Array.Empty<SystemCommandParam>()),

        new(
            "system.monitorOff",
            "System & Power",
            "Turn off display",
            "Puts the display into power-saving standby.",
            Array.Empty<SystemCommandParam>()),

        new(
            "system.sleep",
            "System & Power",
            "Sleep PC",
            "Puts the computer to sleep.",
            Array.Empty<SystemCommandParam>()),

        new(
            "power.keepAwake",
            "System & Power",
            "Keep PC awake",
            "Prevents the PC or display from going to sleep.",
            new[]
            {
                new SystemCommandParam(
                    "mode",
                    "Mode",
                    "choice",
                    Required: true,
                    Choices: new[] { "ac", "kapat", "degistir" })
            }),

        new(
            "power.setScheme",
            "System & Power",
            "Switch power plan",
            "Changes the active Windows power plan.",
            new[]
            {
                new SystemCommandParam(
                    "plan",
                    "Plan",
                    "choice",
                    Required: true,
                    Choices: new[] { "dengeli", "yuksek", "tasarruf" })
            }),

        new(
            "display.project",
            "System & Power",
            "Project screen (Win+P)",
            "Sets the display projection mode.",
            new[]
            {
                new SystemCommandParam(
                    "mode",
                    "Mode",
                    "choice",
                    Required: true,
                    Choices: new[] { "dahili", "kopya", "genislet", "harici" })
            }),

        new(
            "theme.setMode",
            "System & Power",
            "Set light / dark theme",
            "Sets the Windows and app color theme.",
            new[]
            {
                new SystemCommandParam(
                    "mode",
                    "Mode",
                    "choice",
                    Required: true,
                    Choices: new[] { "koyu", "acik", "degistir" }),
                new SystemCommandParam(
                    "scope",
                    "Scope",
                    "choice",
                    Required: false,
                    Choices: new[] { "ikisi", "uygulamalar", "sistem" })
            }),

        new(
            "radio.set",
            "System & Power",
            "Wi-Fi / Bluetooth",
            "Turns the Wi-Fi or Bluetooth radio on, off, or toggles it.",
            new[]
            {
                new SystemCommandParam(
                    "kind",
                    "Radio type",
                    "choice",
                    Required: true,
                    Choices: new[] { "wifi", "bluetooth" }),
                new SystemCommandParam(
                    "state",
                    "State",
                    "choice",
                    Required: true,
                    Choices: new[] { "ac", "kapat", "degistir" })
            }),

        new(
            "shell.shortcut",
            "Keyboard",
            "Send Windows shortcut",
            "Triggers a built-in Windows shell shortcut.",
            new[]
            {
                new SystemCommandParam(
                    "key",
                    "Shortcut",
                    "choice",
                    Required: true,
                    Choices: ShortcutKeys.Keys.ToArray())
            }),

        new(
            "open.settings",
            "System & Power",
            "Open Windows Settings page",
            "Opens the selected Windows Settings page.",
            new[]
            {
                new SystemCommandParam(
                    "page",
                    "Page",
                    "choice",
                    Required: true,
                    Choices: SettingsPages.Keys.ToArray())
            }),

        new(
            "open.folder",
            "Files",
            "Open folder",
            "Opens a special Windows folder.",
            new[]
            {
                new SystemCommandParam(
                    "folder",
                    "Folder",
                    "choice",
                    Required: true,
                    Choices: FolderPaths.Keys.ToArray())
            }),

        new(
            "clipboard.clear",
            "Windows Clipboard",
            "Clear Windows Clipboard",
            "Clears the current Windows Clipboard content.",
            Array.Empty<SystemCommandParam>()),

        new(
            "desktop.switch",
            "Windows",
            "Switch virtual desktop (1–9)",
            "Jumps directly to the specified Windows virtual desktop.",
            new[]
            {
                new SystemCommandParam(
                    "index",
                    "Desktop number",
                    "choice",
                    Required: true,
                    Choices: new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9" })
            })
    };

    public IReadOnlyList<SystemCommandInfo> Commands => CommandList;

    public async Task<AutomationActionResult> ExecuteAsync(SystemCommandCall call, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(call);

        switch (call.Id)
        {
            case "system.lock":
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (NativeMethods.LockWorkStation())
                        {
                            return new AutomationActionResult(AutomationStatus.Dispatched, "Kilitleme istendi.", Sent: true);
                        }
                        int err = Marshal.GetLastWin32Error();
                        return new AutomationActionResult(AutomationStatus.Failed, $"Lock failed (Error code: {err}).");
                    }
                    catch (Exception ex)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Lock error: " + ex.Message);
                    }
                }, token).ConfigureAwait(false);

            case "system.monitorOff":
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        NativeMethods.PostMessage(NativeMethods.HWND_BROADCAST, NativeMethods.WM_SYSCOMMAND, (IntPtr)NativeMethods.SC_MONITORPOWER, (IntPtr)2);
                        return new AutomationActionResult(AutomationStatus.Dispatched, "Ekran kapatma istendi.", Sent: true);
                    }
                    catch (Exception ex)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Display off error: " + ex.Message);
                    }
                }, token).ConfigureAwait(false);

            case "system.sleep":
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (NativeMethods.SetSuspendState(false, false, false))
                        {
                            return new AutomationActionResult(AutomationStatus.Dispatched, "Sleep mode requested.", Sent: true);
                        }
                        return new AutomationActionResult(AutomationStatus.Failed, "Could not enter sleep mode.");
                    }
                    catch (Exception ex)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Sleep mode error: " + ex.Message);
                    }
                }, token).ConfigureAwait(false);

            case "power.keepAwake":
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        string mode = GetArg(call, "mode");
                        lock (KeepAwakeLock)
                        {
                            bool targetActive;
                            if (mode.Equals("degistir", StringComparison.OrdinalIgnoreCase))
                            {
                                targetActive = !_isKeepAwakeActive;
                            }
                            else if (mode.Equals("ac", StringComparison.OrdinalIgnoreCase))
                            {
                                targetActive = true;
                            }
                            else if (mode.Equals("kapat", StringComparison.OrdinalIgnoreCase))
                            {
                                targetActive = false;
                            }
                            else
                            {
                                return new AutomationActionResult(AutomationStatus.Failed, $"Invalid keep-awake mode: '{mode}'.");
                            }

                            if (targetActive)
                            {
                                if (!_isKeepAwakeActive)
                                {
                                    _keepAwakeStopEvent = new ManualResetEventSlim(false);
                                    using var readyEvent = new ManualResetEventSlim(false);

                                    _keepAwakeThread = new Thread(() =>
                                    {
                                        NativeMethods.SetThreadExecutionState(
                                            NativeMethods.EXECUTION_STATE.ES_CONTINUOUS |
                                            NativeMethods.EXECUTION_STATE.ES_SYSTEM_REQUIRED |
                                            NativeMethods.EXECUTION_STATE.ES_DISPLAY_REQUIRED);

                                        readyEvent.Set();

                                        _keepAwakeStopEvent.Wait();

                                        NativeMethods.SetThreadExecutionState(NativeMethods.EXECUTION_STATE.ES_CONTINUOUS);
                                    })
                                    {
                                        IsBackground = true,
                                        Name = "OsKeepAwake"
                                    };

                                    _keepAwakeThread.Start();
                                    readyEvent.Wait();
                                    _isKeepAwakeActive = true;
                                }
                                return new AutomationActionResult(AutomationStatus.Verified, "Keep-awake enabled.", Sent: true);
                            }
                            else
                            {
                                if (_isKeepAwakeActive)
                                {
                                    _keepAwakeStopEvent?.Set();
                                    _keepAwakeThread?.Join(1000);
                                    _keepAwakeStopEvent?.Dispose();
                                    _keepAwakeStopEvent = null;
                                    _keepAwakeThread = null;
                                    _isKeepAwakeActive = false;
                                }
                                return new AutomationActionResult(AutomationStatus.Verified, "Keep-awake disabled.", Sent: true);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Error setting keep-awake: " + ex.Message);
                    }
                }, token).ConfigureAwait(false);

            case "power.setScheme":
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        string plan = GetArg(call, "plan");
                        Guid targetGuid;
                        if (plan.Equals("dengeli", StringComparison.OrdinalIgnoreCase))
                            targetGuid = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
                        else if (plan.Equals("yuksek", StringComparison.OrdinalIgnoreCase))
                            targetGuid = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
                        else if (plan.Equals("tasarruf", StringComparison.OrdinalIgnoreCase))
                            targetGuid = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");
                        else
                            return new AutomationActionResult(AutomationStatus.Failed, $"Invalid power plan: '{plan}'.");

                        uint ret = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref targetGuid);
                        if (ret != 0)
                        {
                            return new AutomationActionResult(AutomationStatus.Failed, $"Could not apply power plan (plan may not exist on this device), code {ret}.");
                        }

                        IntPtr pActive = IntPtr.Zero;
                        try
                        {
                            uint getRet = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out pActive);
                            if (getRet == 0 && pActive != IntPtr.Zero)
                            {
                                Guid activeGuid = Marshal.PtrToStructure<Guid>(pActive);
                                if (activeGuid == targetGuid)
                                {
                                    return new AutomationActionResult(AutomationStatus.Verified, "Power plan applied (verified).", Sent: true);
                                }
                            }
                            return new AutomationActionResult(AutomationStatus.Dispatched, "Power plan applied but could not be verified.", Sent: true);
                        }
                        finally
                        {
                            if (pActive != IntPtr.Zero)
                            {
                                NativeMethods.LocalFree(pActive);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Error setting power plan: " + ex.Message);
                    }
                }, token).ConfigureAwait(false);

            case "display.project":
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        string mode = GetArg(call, "mode");
                        uint topology;
                        if (mode.Equals("dahili", StringComparison.OrdinalIgnoreCase)) topology = 0x00000001;
                        else if (mode.Equals("kopya", StringComparison.OrdinalIgnoreCase)) topology = 0x00000002;
                        else if (mode.Equals("genislet", StringComparison.OrdinalIgnoreCase)) topology = 0x00000004;
                        else if (mode.Equals("harici", StringComparison.OrdinalIgnoreCase)) topology = 0x00000008;
                        else return new AutomationActionResult(AutomationStatus.Failed, $"Invalid display projection mode: '{mode}'.");

                        uint flags = 0x00000080 | topology; // SDC_APPLY | topology
                        int ret = NativeMethods.SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, flags);
                        if (ret == 0)
                        {
                            return new AutomationActionResult(AutomationStatus.Dispatched, "Display layout requested.", Sent: true);
                        }
                        return new AutomationActionResult(AutomationStatus.Failed, $"Could not apply display layout (code {ret}; external monitor may not be connected).");
                    }
                    catch (Exception ex)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Error setting display layout: " + ex.Message);
                    }
                }, token).ConfigureAwait(false);

            case "theme.setMode":
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        string mode = GetArg(call, "mode");
                        string scope = GetArg(call, "scope");
                        if (string.IsNullOrWhiteSpace(scope)) scope = "ikisi";

                        using var key = Registry.CurrentUser.OpenSubKey(
                            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                            writable: true);

                        if (key == null)
                        {
                            return new AutomationActionResult(AutomationStatus.Failed, "Theme registry key not found.");
                        }

                        int currentApps = (key.GetValue("AppsUseLightTheme") as int?) ?? 1;
                        int currentSys = (key.GetValue("SystemUsesLightTheme") as int?) ?? 1;

                        int targetApps = currentApps;
                        int targetSys = currentSys;

                        if (mode.Equals("degistir", StringComparison.OrdinalIgnoreCase))
                        {
                            int inverted = currentApps == 1 ? 0 : 1;
                            targetApps = inverted;
                            targetSys = inverted;
                        }
                        else if (mode.Equals("acik", StringComparison.OrdinalIgnoreCase))
                        {
                            if (scope.Equals("uygulamalar", StringComparison.OrdinalIgnoreCase))
                                targetApps = 1;
                            else if (scope.Equals("sistem", StringComparison.OrdinalIgnoreCase))
                                targetSys = 1;
                            else
                            {
                                targetApps = 1;
                                targetSys = 1;
                            }
                        }
                        else if (mode.Equals("koyu", StringComparison.OrdinalIgnoreCase))
                        {
                            if (scope.Equals("uygulamalar", StringComparison.OrdinalIgnoreCase))
                                targetApps = 0;
                            else if (scope.Equals("sistem", StringComparison.OrdinalIgnoreCase))
                                targetSys = 0;
                            else
                            {
                                targetApps = 0;
                                targetSys = 0;
                            }
                        }
                        else
                        {
                            return new AutomationActionResult(AutomationStatus.Failed, $"Invalid theme mode: '{mode}'.");
                        }

                        if (scope.Equals("uygulamalar", StringComparison.OrdinalIgnoreCase) || scope.Equals("ikisi", StringComparison.OrdinalIgnoreCase) || mode.Equals("degistir", StringComparison.OrdinalIgnoreCase))
                        {
                            key.SetValue("AppsUseLightTheme", targetApps, RegistryValueKind.DWord);
                        }
                        if (scope.Equals("sistem", StringComparison.OrdinalIgnoreCase) || scope.Equals("ikisi", StringComparison.OrdinalIgnoreCase) || mode.Equals("degistir", StringComparison.OrdinalIgnoreCase))
                        {
                            key.SetValue("SystemUsesLightTheme", targetSys, RegistryValueKind.DWord);
                        }

                        NativeMethods.SendMessageTimeout(
                            NativeMethods.HWND_BROADCAST,
                            NativeMethods.WM_SETTINGCHANGE,
                            IntPtr.Zero,
                            "ImmersiveColorSet",
                            NativeMethods.SMTO_ABORTIFHUNG,
                            1000,
                            out _);

                        int readApps = (key.GetValue("AppsUseLightTheme") as int?) ?? -1;
                        int readSys = (key.GetValue("SystemUsesLightTheme") as int?) ?? -1;

                        bool appsOk = !scope.Equals("sistem", StringComparison.OrdinalIgnoreCase) ? (readApps == targetApps) : true;
                        bool sysOk = !scope.Equals("uygulamalar", StringComparison.OrdinalIgnoreCase) ? (readSys == targetSys) : true;

                        if (appsOk && sysOk)
                        {
                            string appliedMode = targetApps == 1 ? "light" : "dark";
                            return new AutomationActionResult(AutomationStatus.Verified, $"Theme set to {appliedMode} (verified).", Sent: true);
                        }

                        return new AutomationActionResult(AutomationStatus.Failed, "Theme setting written but could not be read back.", Sent: true);
                    }
                    catch (Exception ex)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Error setting theme: " + ex.Message);
                    }
                }, token).ConfigureAwait(false);

            case "radio.set":
                try
                {
                    token.ThrowIfCancellationRequested();
                    string kind = GetArg(call, "kind");
                    string state = GetArg(call, "state");

                    var access = await Radio.RequestAccessAsync();
                    if (access != RadioAccessStatus.Allowed)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Radio access denied (Settings > Privacy).");
                    }

                    var radios = await Radio.GetRadiosAsync();
                    var targetKind = kind.Equals("wifi", StringComparison.OrdinalIgnoreCase)
                        ? RadioKind.WiFi
                        : RadioKind.Bluetooth;

                    var matched = radios.Where(r => r.Kind == targetKind).ToList();
                    if (matched.Count == 0)
                    {
                        string radioName = targetKind == RadioKind.WiFi ? "Wi-Fi" : "Bluetooth";
                        return new AutomationActionResult(AutomationStatus.Failed, $"Bu cihazda {radioName} radyosu yok.");
                    }

                    RadioState targetState;
                    if (state.Equals("degistir", StringComparison.OrdinalIgnoreCase))
                    {
                        targetState = matched[0].State == RadioState.On
                            ? RadioState.Off
                            : RadioState.On;
                    }
                    else if (state.Equals("ac", StringComparison.OrdinalIgnoreCase))
                    {
                        targetState = RadioState.On;
                    }
                    else if (state.Equals("kapat", StringComparison.OrdinalIgnoreCase))
                    {
                        targetState = RadioState.Off;
                    }
                    else
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, $"Invalid radio state: '{state}'.");
                    }

                    foreach (var r in matched)
                    {
                        token.ThrowIfCancellationRequested();
                        var setResult = await r.SetStateAsync(targetState);
                        if (setResult != RadioAccessStatus.Allowed)
                        {
                            return new AutomationActionResult(AutomationStatus.Failed, "Could not set radio state (access denied).");
                        }
                    }

                    bool allMatched = matched.All(r => r.State == targetState);
                    string kindLabel = targetKind == RadioKind.WiFi ? "Wi-Fi" : "Bluetooth";
                    string stateLabel = targetState == RadioState.On ? "turned on" : "turned off";

                    if (allMatched)
                    {
                        return new AutomationActionResult(AutomationStatus.Verified, $"{kindLabel} {stateLabel} (geri okundu).", Sent: true);
                    }
                    return new AutomationActionResult(AutomationStatus.Dispatched, $"{kindLabel} {stateLabel} request sent.", Sent: true);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return new AutomationActionResult(AutomationStatus.Failed, "Error setting radio: " + ex.Message);
                }

            case "shell.shortcut":
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        string key = GetArg(call, "key");
                        if (!TrySendShortcut(key, out string error))
                            return new AutomationActionResult(AutomationStatus.Failed, error);

                        return new AutomationActionResult(AutomationStatus.Dispatched, "Shortcut sent.", Sent: true);
                    }
                    catch (Exception ex)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Error sending shortcut: " + ex.Message);
                    }
                }, token).ConfigureAwait(false);

            case "open.settings":
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        string page = GetArg(call, "page");
                        if (SettingsPages.TryGetValue(page, out string? uri))
                        {
                            var psi = new ProcessStartInfo(uri)
                            {
                                UseShellExecute = true
                            };
                            Process.Start(psi);
                            return new AutomationActionResult(AutomationStatus.Dispatched, "Settings page opened.", Sent: true);
                        }
                        return new AutomationActionResult(AutomationStatus.Failed, $"Invalid settings page: '{page}'.");
                    }
                    catch (Exception ex)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Error opening settings page: " + ex.Message);
                    }
                }, token).ConfigureAwait(false);

            case "open.folder":
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        string folder = GetArg(call, "folder");
                        if (FolderPaths.TryGetValue(folder, out string? shellPath))
                        {
                            string arg = shellPath.Contains(' ') ? $"\"{shellPath}\"" : shellPath;
                            var psi = new ProcessStartInfo("explorer.exe", arg)
                            {
                                UseShellExecute = true
                            };
                            Process.Start(psi);
                            return new AutomationActionResult(AutomationStatus.Dispatched, "Folder opened.", Sent: true);
                        }
                        return new AutomationActionResult(AutomationStatus.Failed, $"Invalid folder: '{folder}'.");
                    }
                    catch (Exception ex)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Error opening folder: " + ex.Message);
                    }
                }, token).ConfigureAwait(false);

            case "clipboard.clear":
                try
                {
                    bool opened = false;
                    for (int i = 0; i < 3; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (Win32SharedNative.OpenClipboard(IntPtr.Zero))
                        {
                            opened = true;
                            break;
                        }
                        if (i < 2)
                        {
                            await Task.Delay(50, token).ConfigureAwait(false);
                        }
                    }

                    if (!opened)
                    {
                        return new AutomationActionResult(AutomationStatus.Failed, "Clipboard is open in another application.");
                    }

                    IClipboardBackend? clipboardBackend = null;
                    bool beforeCalled = false;
                    try
                    {
                        clipboardBackend = ClipboardEngine.Service.Backend;
                        MacroClipboardStashContext.BeforeOwnWrite(clipboardBackend);
                        beforeCalled = true;
                        Win32SharedNative.EmptyClipboard();
                    }
                    finally
                    {
                        Win32SharedNative.CloseClipboard();
                        if (beforeCalled && clipboardBackend != null)
                            MacroClipboardStashContext.AfterOwnWrite(clipboardBackend);
                    }

                    int count = NativeMethods.CountClipboardFormats();
                    if (count == 0)
                    {
                        return new AutomationActionResult(AutomationStatus.Verified, "Pano temizlendi (geri okundu).", Sent: true);
                    }
                    return new AutomationActionResult(AutomationStatus.Failed, "Pano temizlenemedi.");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return new AutomationActionResult(AutomationStatus.Failed, "Error clearing clipboard: " + ex.Message);
                }

            case "desktop.switch":
                try
                {
                    string rawIdx = GetArg(call, "index");
                    if (!int.TryParse(rawIdx, out int targetIdx) || targetIdx < 1 || targetIdx > 9)
                        return new AutomationActionResult(AutomationStatus.Failed, $"Invalid desktop number: '{rawIdx}' (must be 1-9).");

                    byte[]? ids;
                    byte[]? currentId;
                    using (var vdKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops", false))
                    {
                        ids = vdKey?.GetValue("VirtualDesktopIDs") as byte[];
                        currentId = vdKey?.GetValue("CurrentVirtualDesktop") as byte[];
                    }

                    if (!TryResolveDesktopSwitchDelta(ids, currentId, targetIdx, out int delta, out _, out string vdErr))
                        return new AutomationActionResult(AutomationStatus.Failed, vdErr);

                    if (delta == 0)
                        return new AutomationActionResult(AutomationStatus.Verified, $"Already on Desktop {targetIdx}.", Sent: false);

                    string shortcut = delta > 0 ? "sonrakimasaustu" : "oncekimasaustu";
                    int stepsCount = Math.Abs(delta);
                    for (int i = 0; i < stepsCount; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!TrySendShortcut(shortcut, out string scErr))
                            return new AutomationActionResult(AutomationStatus.Failed, scErr);
                        if (i + 1 < stepsCount)
                            await Task.Delay(35, token).ConfigureAwait(false);
                    }

                    return new AutomationActionResult(AutomationStatus.Dispatched, $"Switched to Desktop {targetIdx}.", Sent: true);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return new AutomationActionResult(AutomationStatus.Failed, "Error switching desktop: " + ex.Message);
                }

            default:
                return new AutomationActionResult(AutomationStatus.Unsupported, $"Bilinmeyen sistem komutu: '{call.Id}'.");
        }
    }

    private static string GetArg(SystemCommandCall call, string name)
    {
        if (call.Args != null && call.Args.TryGetValue(name, out string? val) && val != null)
        {
            return val.Trim();
        }
        return string.Empty;
    }

    internal static bool TryResolveDesktopSwitchDelta(
        byte[]? virtualDesktopIds,
        byte[]? currentDesktopId,
        int targetOneBased,
        out int delta,
        out int totalCount,
        out string error)
    {
        delta = 0;
        totalCount = 0;
        error = string.Empty;

        if (virtualDesktopIds == null || virtualDesktopIds.Length < 16 || virtualDesktopIds.Length % 16 != 0)
        {
            error = "Could not read Windows virtual desktop list (only one desktop may exist).";
            return false;
        }
        if (currentDesktopId == null || currentDesktopId.Length != 16)
        {
            error = "Could not read current virtual desktop ID.";
            return false;
        }

        totalCount = virtualDesktopIds.Length / 16;
        if (targetOneBased < 1 || targetOneBased > totalCount)
        {
            error = $"Desktop {targetOneBased} not found ({totalCount} total).";
            return false;
        }

        int currentIndex = -1;
        var currentSpan = currentDesktopId.AsSpan(0, 16);
        for (int i = 0; i < totalCount; i++)
        {
            if (virtualDesktopIds.AsSpan(i * 16, 16).SequenceEqual(currentSpan))
            {
                currentIndex = i;
                break;
            }
        }

        if (currentIndex < 0)
        {
            error = "Active desktop not found in desktop list.";
            return false;
        }

        delta = (targetOneBased - 1) - currentIndex;
        return true;
    }

    internal static bool TrySendShortcut(string key) => TrySendShortcut(key, out _);

    private static bool TrySendShortcut(string key, out string error)
    {
        if (!TryGetShortcutKeys(key, out var modifiers, out ushort mainKey, out bool mainExtended))
        {
            error = $"Invalid shortcut key: '{key}'.";
            return false;
        }

        var inputs = new List<NativeMethods.INPUT>();
        foreach (var mod in modifiers)
        {
            bool isExtended = mod == NativeMethods.VK_LWIN;
            inputs.Add(NativeMethods.CreateKeyboardInput(mod, keyUp: false, extended: isExtended));
        }

        inputs.Add(NativeMethods.CreateKeyboardInput(mainKey, keyUp: false, extended: mainExtended));
        inputs.Add(NativeMethods.CreateKeyboardInput(mainKey, keyUp: true, extended: mainExtended));

        for (int i = modifiers.Length - 1; i >= 0; i--)
        {
            ushort mod = modifiers[i];
            bool isExtended = mod == NativeMethods.VK_LWIN;
            inputs.Add(NativeMethods.CreateKeyboardInput(mod, keyUp: true, extended: isExtended));
        }

        var inputArr = inputs.ToArray();
        uint sent = NativeMethods.SendInput((uint)inputArr.Length, inputArr, Marshal.SizeOf<NativeMethods.INPUT>());
        if (sent != (uint)inputArr.Length)
        {
            error = "Could not send shortcut (UIPI: an elevated window may be in foreground).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryGetShortcutKeys(string key, out ushort[] modifiers, out ushort mainKey, out bool mainExtended)
    {
        modifiers = Array.Empty<ushort>();
        mainKey = 0;
        mainExtended = false;

        switch (key.ToLowerInvariant())
        {
            case "hizliayarlar": // Win+A
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x41; // 'A'
                return true;

            case "bildirimler": // Win+N
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x4E; // 'N'
                return true;

            case "pano": // Win+V
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x56; // 'V'
                return true;

            case "masaustu": // Win+D
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x44; // 'D'
                return true;

            case "gorevgorunumu": // Win+Tab
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = NativeMethods.VK_TAB; // 0x09
                return true;

            case "sonrakimasaustu": // Ctrl+Win+Right
                modifiers = new ushort[] { NativeMethods.VK_LCONTROL, NativeMethods.VK_LWIN };
                mainKey = NativeMethods.VK_RIGHT; // 0x27
                mainExtended = true;
                return true;

            case "oncekimasaustu": // Ctrl+Win+Left
                modifiers = new ushort[] { NativeMethods.VK_LCONTROL, NativeMethods.VK_LWIN };
                mainKey = NativeMethods.VK_LEFT; // 0x25
                mainExtended = true;
                return true;

            case "yenimasaustu": // Ctrl+Win+D
                modifiers = new ushort[] { NativeMethods.VK_LCONTROL, NativeMethods.VK_LWIN };
                mainKey = 0x44; // 'D'
                return true;

            case "masaustunukapat": // Ctrl+Win+F4
                modifiers = new ushort[] { NativeMethods.VK_LCONTROL, NativeMethods.VK_LWIN };
                mainKey = NativeMethods.VK_F4; // 0x73
                return true;

            case "ekranalintisi": // Win+Shift+S
                modifiers = new ushort[] { NativeMethods.VK_LSHIFT, NativeMethods.VK_LWIN };
                mainKey = 0x53; // 'S'
                return true;

            case "dosyagezgini": // Win+E
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x45; // 'E'
                return true;

            case "dikte": // Win+H
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x48; // 'H'
                return true;

            case "emoji": // Win+. (VK_OEM_PERIOD 0xBE)
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = NativeMethods.VK_OEM_PERIOD; // 0xBE
                return true;

            case "calistir": // Win+R
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x52; // 'R'
                return true;

            case "ayarlar": // Win+I
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x49; // 'I'
                return true;

            case "arama": // Win+S
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x53; // 'S'
                return true;

            case "kucult": // Win+M
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x4D; // 'M'
                return true;

            case "sescikisi": // Win+Ctrl+V
                modifiers = new ushort[] { NativeMethods.VK_LCONTROL, NativeMethods.VK_LWIN };
                mainKey = 0x56; // 'V'
                return true;

            case "yayinla": // Win+K
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = 0x4B; // 'K'
                return true;

            case "monitoreatsol": // Win+Shift+Left
                modifiers = new ushort[] { NativeMethods.VK_LSHIFT, NativeMethods.VK_LWIN };
                mainKey = NativeMethods.VK_LEFT;
                mainExtended = true;
                return true;

            case "monitoreatsag": // Win+Shift+Right
                modifiers = new ushort[] { NativeMethods.VK_LSHIFT, NativeMethods.VK_LWIN };
                mainKey = NativeMethods.VK_RIGHT;
                mainExtended = true;
                return true;

            case "yaslasol": // Win+Left
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = NativeMethods.VK_LEFT;
                mainExtended = true;
                return true;

            case "yaslasag": // Win+Right
                modifiers = new ushort[] { NativeMethods.VK_LWIN };
                mainKey = NativeMethods.VK_RIGHT;
                mainExtended = true;
                return true;

            default:
                return false;
        }
    }

    private static class NativeMethods
    {
        public static readonly IntPtr HWND_BROADCAST = (IntPtr)0xFFFF;
        public const uint WM_SYSCOMMAND = 0x0112;
        public const int SC_MONITORPOWER = 0xF170;
        public const uint WM_SETTINGCHANGE = 0x001A;
        public const uint SMTO_ABORTIFHUNG = 0x0002;

        public const uint INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;

        public const ushort VK_TAB = 0x09;
        public const ushort VK_LEFT = 0x25;
        public const ushort VK_RIGHT = 0x27;
        public const ushort VK_LWIN = 0x5B;
        public const ushort VK_F4 = 0x73;
        public const ushort VK_LSHIFT = 0xA0;
        public const ushort VK_LCONTROL = 0xA2;
        public const ushort VK_OEM_PERIOD = 0xBE;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool LockWorkStation();

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            string lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DllImport("powrprof.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetSuspendState(
            [MarshalAs(UnmanagedType.Bool)] bool hibernate,
            [MarshalAs(UnmanagedType.Bool)] bool forceCritical,
            [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);

        [Flags]
        public enum EXECUTION_STATE : uint
        {
            ES_SYSTEM_REQUIRED = 0x00000001,
            ES_DISPLAY_REQUIRED = 0x00000002,
            ES_CONTINUOUS = 0x80000000
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern EXECUTION_STATE SetThreadExecutionState(EXECUTION_STATE esFlags);

        [DllImport("powrprof.dll", SetLastError = true)]
        public static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

        [DllImport("powrprof.dll", SetLastError = true)]
        public static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr LocalFree(IntPtr hMem);

        [DllImport("user32.dll")]
        public static extern int SetDisplayConfig(
            uint numPathArrayElements,
            IntPtr pathArray,
            uint numModeInfoArrayElements,
            IntPtr modeInfoArray,
            uint flags);

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;

            [FieldOffset(0)]
            public KEYBDINPUT ki;

            [FieldOffset(0)]
            public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, [MarshalAs(UnmanagedType.LPArray), In] INPUT[] pInputs, int cbSize);

        public static INPUT CreateKeyboardInput(ushort vk, bool keyUp, bool extended)
        {
            uint flags = 0;
            if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
            if (keyUp) flags |= KEYEVENTF_KEYUP;

            return new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = vk,
                        wScan = 0,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = UIntPtr.Zero
                    }
                }
            };
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int CountClipboardFormats();
    }
}
