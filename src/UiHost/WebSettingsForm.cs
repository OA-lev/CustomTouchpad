#nullable enable
using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CustomTouchpad;

internal sealed class WebSettingsForm : Form
{
    private const string VirtualHost = "app.customtouchpad.local";
    private readonly BridgeRouter _router;
    private readonly Action _onFallbackClassic;
    private readonly int? _remoteDebuggingPort;
    private readonly string? _customUserDataFolder;
    private WebView2? _webView;
    private CoreWebView2Environment? _env;
    private bool _pickerSuspended;
    private FormWindowState _stateBeforePicker = FormWindowState.Normal;
    private PickerMiniHudForm? _pickerHud;
    private bool _ready;
    private bool _cleaned;
    private bool _programmaticClose;

    internal void CloseToTray()
    {
        _programmaticClose = true;
        Close();
    }

    public WebSettingsForm(
        BridgeRouter router,
        Action onFallbackClassic,
        bool skipWebViewInit = false,
        int? remoteDebuggingPort = null,
        string? customUserDataFolder = null)
    {
        _router = router;
        _onFallbackClassic = onFallbackClassic;
        _remoteDebuggingPort = remoteDebuggingPort;
        _customUserDataFolder = customUserDataFolder;

        Text = "CustomTouchpad";
        Icon = AppIcons.App;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.Body;
        ApplyClampedBoundsForArea(GetInitialScreenWorkingArea(), centerIfNeeded: false);
        WindowState = FormWindowState.Maximized;
        UiTheme.SetTheme(AyarlarYoneticisi.AktifAyarlar.tema);
        BackColor = UiTheme.Dark ? Color.FromArgb(0x0E, 0x0D, 0x0C) : Color.FromArgb(0xF5, 0xEF, 0xE4);

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = BackColor
        };
        Controls.Add(_webView);

        if (!skipWebViewInit)
            Load += async (_, _) => await InitializeWebViewAsync();
    }

    internal static (Size InitialSize, Size MinSize) ComputeClampedWindowSizes(Rectangle workingArea)
    {
        if (workingArea.Width <= 0 || workingArea.Height <= 0)
            return (new Size(1160, 760), new Size(920, 620));

        int maxW = Math.Max(480, workingArea.Width - 24);
        int maxH = Math.Max(360, workingArea.Height - 24);
        int initW = Math.Min(1160, maxW);
        int initH = Math.Min(760, maxH);
        int minW = Math.Min(920, initW);
        int minH = Math.Min(620, initH);
        return (new Size(initW, initH), new Size(minW, minH));
    }

    internal static bool HasValidWwwRoot(string baseDirectory, out string wwwrootPath, out string indexPath)
    {
        wwwrootPath = Path.Combine(baseDirectory, "wwwroot");
        indexPath = Path.Combine(wwwrootPath, "index.html");
        return Directory.Exists(wwwrootPath) && File.Exists(indexPath);
    }

    private static Rectangle GetInitialScreenWorkingArea()
        => (Screen.FromPoint(Cursor.Position) ?? Screen.PrimaryScreen)?.WorkingArea ?? Rectangle.Empty;

    private void ApplyClampedBoundsToCurrentScreen()
    {
        Rectangle area = (Screen.FromControl(this) ?? Screen.PrimaryScreen)?.WorkingArea ?? Rectangle.Empty;
        ApplyClampedBoundsForArea(area, centerIfNeeded: true);
    }

    private void ApplyClampedBoundsForArea(Rectangle area, bool centerIfNeeded)
    {
        var (initSize, minSize) = ComputeClampedWindowSizes(area);
        MinimumSize = minSize;
        Size = initSize;
        if (centerIfNeeded && area.Width > 0 && area.Height > 0)
        {
            bool overflows = Left < area.Left || Top < area.Top || Right > area.Right || Bottom > area.Bottom;
            if (overflows)
            {
                int x = area.Left + Math.Max(0, (area.Width - Width) / 2);
                int y = area.Top + Math.Max(0, (area.Height - Height) / 2);
                Location = new Point(x, y);
            }
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (WindowState == FormWindowState.Normal)
            ApplyClampedBoundsToCurrentScreen();
    }

    internal bool IsPickerSuspended => _pickerSuspended;
    internal PickerMiniHudForm? CurrentPickerHud => _pickerHud;

    public void SuspendForElementPicker(bool suspend)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => SuspendForElementPicker(suspend)); } catch (InvalidOperationException) { }
            return;
        }
        if (suspend == _pickerSuspended) return;
        _pickerSuspended = suspend;
        if (suspend)
        {
            bool wasVisible = IsHandleCreated && Visible;
            _stateBeforePicker = WindowState == FormWindowState.Minimized ? FormWindowState.Normal : WindowState;
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = false;
            if (wasVisible) ShowPickerHud();
        }
        else
        {
            ClosePickerHud();
            if (!ShowInTaskbar)
                ShowInTaskbar = true;
            WindowState = _stateBeforePicker == FormWindowState.Minimized ? FormWindowState.Normal : _stateBeforePicker;
            Activate();
        }
    }

    private void ShowPickerHud()
    {
        ClosePickerHud();
        _pickerHud = new PickerMiniHudForm(() =>
        {
            AltGrWindowPicker.CancelAllActive();
            SuspendForElementPicker(false);
        });
        _pickerHud.Show();
    }

    private void ClosePickerHud()
    {
        if (_pickerHud == null) return;
        try { if (!_pickerHud.IsDisposed) _pickerHud.Close(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("ui", "picker-hud.close", "Could not close picker HUD.", error: ex); }
        try { _pickerHud.Dispose(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("ui", "picker-hud.dispose", "Could not dispose picker HUD.", error: ex); }
        _pickerHud = null;
    }

    public void SyncHostThemeColors()
    {
        if (IsDisposed) return;
        Color bg = UiTheme.Dark ? Color.FromArgb(0x0E, 0x0D, 0x0C) : Color.FromArgb(0xF5, 0xEF, 0xE4);
        if (BackColor != bg)
            BackColor = bg;
        if (_webView != null && !_webView.IsDisposed && _webView.DefaultBackgroundColor != bg)
            _webView.DefaultBackgroundColor = bg;
    }

    public void PostEvent(string eventName, object? payload)
    {
        if (!_ready || IsDisposed || _webView?.CoreWebView2 == null) return;
        void Send()
        {
            if (!_ready || IsDisposed || _webView?.CoreWebView2 == null) return;
            try
            {
                if (string.Equals(eventName, "app.stateChanged", StringComparison.Ordinal))
                    SyncHostThemeColors();
                _webView.CoreWebView2.PostWebMessageAsJson(BridgeProtocol.SerializeEvent(eventName, payload));
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }
        if (InvokeRequired)
        {
            try { BeginInvoke(Send); } catch (InvalidOperationException) { }
        }
        else Send();
    }

    private async Task InitializeWebViewAsync()
    {
        if (_webView == null || IsDisposed) return;
        try
        {
            if (!HasValidWwwRoot(AppContext.BaseDirectory, out string wwwroot, out string indexPath))
            {
                MacroTrace.Warn(
                    "ui",
                    "webview-wwwroot-missing",
                    "Modern UI assets (wwwroot\\index.html) are missing; falling back to classic UI.",
                    new { wwwroot, indexPath });
                if (!IsDisposed)
                {
                    _onFallbackClassic();
                    if (Environment.UserInteractive && !Program.TestHookEnabled && !_remoteDebuggingPort.HasValue)
                    {
                        try
                        {
                            MessageBox.Show(
                                "Modern UI files (wwwroot\\index.html) were not found. Opening Classic UI instead.",
                                "CustomTouchpad",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            MacroTrace.Limited("ui", "webview.wwwroot-dialog", "Could not display missing wwwroot warning.", error: ex);
                        }
                    }
                    Close();
                }
                return;
            }

            string userDataFolder = !string.IsNullOrWhiteSpace(_customUserDataFolder)
                ? _customUserDataFolder
                : Path.Combine(
                    Path.GetDirectoryName(AyarlarYoneticisi.DosyaYolu) is { Length: > 0 } settingsDir
                        ? settingsDir
                        : Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "CustomTouchpad"),
                    "WebView2");
            Directory.CreateDirectory(userDataFolder);

            CoreWebView2EnvironmentOptions? options = _remoteDebuggingPort.HasValue
                ? new CoreWebView2EnvironmentOptions($"--remote-debugging-port={_remoteDebuggingPort.Value}")
                : null;
            _env = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder, options: options);
            if (_webView == null || IsDisposed) { _env = null; return; }

            await _webView.EnsureCoreWebView2Async(_env);
            if (_webView == null || IsDisposed || _webView.CoreWebView2 == null) return;

            var core = _webView.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = true;
            if (!_remoteDebuggingPort.HasValue)
            {
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            }

            core.SetVirtualHostNameToFolderMapping(VirtualHost, wwwroot, CoreWebView2HostResourceAccessKind.Allow);
            core.NavigationStarting += OnNavigationStarting;
            core.FrameNavigationStarting += OnNavigationStarting;
            core.NewWindowRequested += OnNewWindowRequested;
            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationCompleted += OnNavigationCompleted;
            core.ProcessFailed += OnProcessFailed;

            core.Navigate($"https://{VirtualHost}/index.html");
        }
        catch (Exception ex)
        {
            MacroTrace.Warn("ui", "webview-init-failed", "WebView2 failed to initialize; falling back to classic UI.", error: ex);
            if (!IsDisposed)
            {
                _onFallbackClassic();
                Close();
            }
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (IsDisposed) return;
        _ready = e.IsSuccess;
        if (_ready)
            PostEvent("app.stateChanged", _router.Overview.BuildStatePayload());
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, VirtualHost, StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        MacroTrace.Warn("ui", "webview-process-failed", "WebView2 subprocess failed.", new { kind = e.ProcessFailedKind.ToString() });
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var srcUri)
                || srcUri.Scheme != Uri.UriSchemeHttps
                || !string.Equals(srcUri.Host, VirtualHost, StringComparison.OrdinalIgnoreCase))
                return;
            string raw = e.WebMessageAsJson;
            if (!BridgeProtocol.TryParseRequest(raw, out var req, out var parseError) || req == null)
            {
                PostJson(BridgeProtocol.SerializeResponse(new BridgeResponse("res", "", false, null, parseError)));
                return;
            }
            var response = await _router.HandleAsync(req).ConfigureAwait(true);
            PostJson(BridgeProtocol.SerializeResponse(response));
        }
        catch (Exception ex)
        {
            PostJson(BridgeProtocol.SerializeResponse(new BridgeResponse("res", "", false, null, ex.Message)));
        }
    }

    private void PostJson(string json)
    {
        if (IsDisposed || _webView?.CoreWebView2 == null) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => PostJson(json)); } catch (InvalidOperationException) { }
            return;
        }
        try { _webView.CoreWebView2.PostWebMessageAsJson(json); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        bool userClosed = !_programmaticClose && e.CloseReason == CloseReason.UserClosing;
        bool minimizeToTray = AyarlarYoneticisi.AktifAyarlar.tepsiye_kucult;
        if (_pickerSuspended && e.CloseReason == CloseReason.UserClosing)
            SuspendForElementPicker(false);
        CleanupWebView();
        base.OnFormClosing(e);
        if (userClosed && !Program.Exiting)
        {
            if (!minimizeToTray) Program.ExitApplication();
            else Program.Tuval?.NotifyMinimizedToTrayOnce();
        }
    }

    private void CleanupWebView()
    {
        Program.SetOnboardingPassiveMode(false);
        ClosePickerHud();
        if (_cleaned) return;
        _cleaned = true;
        _ready = false;
        if (_webView != null)
        {
            try
            {
                if (_webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.NavigationStarting -= OnNavigationStarting;
                    _webView.CoreWebView2.FrameNavigationStarting -= OnNavigationStarting;
                    _webView.CoreWebView2.NewWindowRequested -= OnNewWindowRequested;
                    _webView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                    _webView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
                    _webView.CoreWebView2.ProcessFailed -= OnProcessFailed;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("ui", "webview.unhook", "Could not detach WebView2 events.", error: ex); }
            try { Controls.Remove(_webView); }
            catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("ui", "webview.remove", "Could not remove WebView2 control.", error: ex); }
            try { _webView.Dispose(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("ui", "webview.dispose", "Could not dispose WebView2.", error: ex); }
            _webView = null;
        }
        _env = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) CleanupWebView();
        base.Dispose(disposing);
    }
}
