#nullable enable
using System;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed class WebSettingsHost : ISettingsWindowHost
{
    private readonly BridgeRouter _router;
    private WebSettingsForm? _form;
    private LegacySettingsHost? _classicFallback;

    public WebSettingsHost(BridgeRouter router)
    {
        _router = router;
    }

    public bool IsVisible => (_form != null && !_form.IsDisposed && _form.Visible) || (_classicFallback?.IsVisible ?? false);

    public void Show()
    {
        if (_classicFallback != null && _classicFallback.IsVisible)
        {
            _classicFallback.Show();
            return;
        }

        if (_form != null && !_form.IsDisposed && _form.InvokeRequired)
        {
            try { _form.BeginInvoke(Show); } catch (InvalidOperationException) { }
            return;
        }

        if (_form == null || _form.IsDisposed)
        {
            _form = new WebSettingsForm(_router, OpenClassicUi);
            _form.FormClosed += (_, _) => _form = null;
        }
        _form.Show();
        if (!_form.ShowInTaskbar)
            _form.ShowInTaskbar = true;
        if (_form.WindowState == FormWindowState.Minimized)
            _form.WindowState = FormWindowState.Normal;
        _form.Activate();
    }

    public void Hide()
    {
        if (_form != null && !_form.IsDisposed)
        {
            if (_form.InvokeRequired)
            {
                try { _form.BeginInvoke(Hide); } catch (InvalidOperationException) { }
                return;
            }
            _form.CloseToTray(); // Dispose completely on close: frees WebView2 resources while staying in tray.
        }
        _classicFallback?.Hide();
    }

    public void SuspendForElementPicker(bool suspend)
    {
        if (_form != null && !_form.IsDisposed)
            _form.SuspendForElementPicker(suspend);
        _classicFallback?.SuspendForElementPicker(suspend);
    }

    public void NotifyStateChanged()
    {
        if (_form != null && !_form.IsDisposed && _form.Visible)
            _form.PostEvent("app.stateChanged", _router.Overview.BuildStatePayload());
    }

    public void PostEvent(string eventName, object? payload)
    {
        if (_form != null && !_form.IsDisposed)
            _form.PostEvent(eventName, payload);
    }

    public void OpenClassicUi()
    {
        var current = _form;
        _form = null;
        if (current != null && !current.IsDisposed)
        {
            try { current.Close(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("ui", "web-host.close", "Could not close WebView2 window.", error: ex); }
        }
        _classicFallback ??= new LegacySettingsHost();
        _classicFallback.Show();
    }

    public void Dispose()
    {
        if (_form != null && !_form.IsDisposed)
            _form.Dispose();
        _form = null;
        _classicFallback?.Dispose();
        _classicFallback = null;
    }
}
