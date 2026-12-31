using System.Drawing;
using System.Windows.Forms;

namespace CustomTouchpad;

// UI-thread lifetime; independent of the AltGr selection overlay.
internal sealed class WindowsLocateOverlay : IDisposable
{
    private readonly List<AltGrWindowPicker.PickerOverlay> _frames = new();
    private WindowsLocateWindows? _editors;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1500 };
    internal WindowsLocateOverlay() { _timer.Tick += (_, _) => Clear(); Application.ApplicationExit += Exit; }
    internal static bool CanShow(Rectangle bounds, Rectangle screen) => bounds.Width > 1 && bounds.Height > 1
        && Rectangle.Intersect(bounds, screen) is { Width: > 1, Height: > 1 };
    internal string Show(WindowsLocateResult result)
    {
        Clear();
        if (result.Minimized || result.Count == 0 || result.Status is not (WindowsLocateStatus.Found or WindowsLocateStatus.Ambiguous)) return result.Message;
        int visible = 0;
        var items = result.Items.Take(8).Where(item => CanShow(item.Bounds, SystemInformation.VirtualScreen)).ToArray();
        try {
            _editors = WindowsLocateWindows.Suspend(items.Select(item => item.Bounds).ToArray());
            foreach (var item in items) {
                if (!CanShow(item.Bounds, SystemInformation.VirtualScreen)) continue;
                var frame = new AltGrWindowPicker.PickerOverlay(); _frames.Add(frame);
                frame.Show(item.Bounds, result.Count > 1 ? "Birden çok eşleşme" : "Bulundu • " + item.ControlType,
                    result.Count > 1 ? Color.FromArgb(255, 199, 109) : Color.LimeGreen); visible++;
            }
            if (visible > 0) _timer.Start(); else Clear();
            return visible == 0 ? result.Message + " Sınırlar boş veya ekran dışında; gösterilemiyor." : result.Message;
        } catch { Clear(); throw; }
    }
    internal void Clear()
    {
        _timer.Stop();
        try { foreach (var frame in _frames) frame.Dispose(); }
        finally { _frames.Clear(); _editors?.Dispose(); _editors = null; }
    }
    private void Exit(object? sender, EventArgs args) => Clear();
    public void Dispose() { Application.ApplicationExit -= Exit; Clear(); _timer.Dispose(); }
}
