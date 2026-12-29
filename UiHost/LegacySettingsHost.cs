#nullable enable
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed class LegacySettingsHost : ISettingsWindowHost
{
    private AyarlarArayuzu? _form;
    private bool _pickerSuspended;
    private FormWindowState _stateBeforePicker = FormWindowState.Normal;

    public LegacySettingsHost(AyarlarArayuzu? initialForm = null)
    {
        _form = initialForm;
        if (_form != null) Program.KontrolMerkezi = _form;
    }

    public bool IsVisible => _form != null && !_form.IsDisposed && _form.Visible;

    public void Show()
    {
        if (_form == null || _form.IsDisposed)
        {
            _form = new AyarlarArayuzu();
            Program.KontrolMerkezi = _form;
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
        if (_form != null && !_form.IsDisposed && _form.Visible)
            _form.Hide();
    }

    public void SuspendForElementPicker(bool suspend)
    {
        if (_form == null || _form.IsDisposed || suspend == _pickerSuspended) return;
        _pickerSuspended = suspend;
        if (suspend)
        {
            _stateBeforePicker = _form.WindowState == FormWindowState.Minimized ? FormWindowState.Normal : _form.WindowState;
            _form.WindowState = FormWindowState.Minimized;
            _form.ShowInTaskbar = false;
        }
        else
        {
            _form.Show();
            if (!_form.ShowInTaskbar)
                _form.ShowInTaskbar = true;
            _form.WindowState = _stateBeforePicker == FormWindowState.Minimized ? FormWindowState.Normal : _stateBeforePicker;
            _form.Activate();
        }
    }

    public void NotifyStateChanged()
    {
        // AyarlarArayuzu subscribes directly to Program.StateChanged.
    }

    public void PostEvent(string eventName, object? payload)
    {
    }

    public void OpenClassicUi() => Show();

    public void Dispose()
    {
        if (_form != null && !_form.IsDisposed)
            _form.Dispose();
        _form = null;
    }
}
