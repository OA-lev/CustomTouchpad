using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace CustomTouchpad;

// UI-thread scope. Only windows belonging to this application's OpenForms collection are affected.
internal sealed class WindowsLocateWindows : IDisposable
{
    internal sealed record Entry(Rectangle Bounds, bool Minimized, Action Minimize, Action Restore);
    private readonly List<Action> _restore = new();
    internal WindowsLocateWindows(IEnumerable<Entry> windows, IReadOnlyList<Rectangle> targets)
    {
        try {
            foreach (var window in windows) {
                if (window.Minimized || !targets.Any(r => r.IntersectsWith(window.Bounds))) continue;
                _restore.Add(window.Restore); window.Minimize();
            }
        } catch { Dispose(); throw; }
    }
    internal static WindowsLocateWindows Suspend(IReadOnlyList<Rectangle> targets)
    {
        var entries = new List<Entry>();
        foreach (var form in Application.OpenForms.Cast<Form>().ToArray()) {
            if (form.IsDisposed || !form.Visible || !form.IsHandleCreated) continue;
            var handle = form.Handle;
            var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
            if (!GetWindowPlacement(handle, ref placement)) throw new InvalidOperationException("Editör penceresinin durumu okunamadı.");
            var saved = placement;
            bool Alive() => !form.IsDisposed && form.IsHandleCreated && form.Handle == handle && Win32SharedNative.IsWindow(handle);
            entries.Add(new(form.Bounds, form.WindowState == FormWindowState.Minimized,
                () => { if (Alive()) Win32SharedNative.ShowWindow(handle, 7); },
                () => { if (Alive() && !SetWindowPlacement(handle, ref saved)) throw new InvalidOperationException("Editörün önceki durumu geri yüklenemedi."); }));
        }
        return new(entries, targets);
    }
    public void Dispose()
    {
        for (int i = _restore.Count - 1; i >= 0; i--) {
            try { _restore[i](); } catch (Exception ex) { MacroTrace.Warn("locate", "editor.restore", "Editör durumu geri yüklenemedi.", error: ex); }
        }
        _restore.Clear();
    }
    [StructLayout(LayoutKind.Sequential)] private struct Placement {
        public int Length, Flags, ShowCmd; public Point Minimum, Maximum; public RectangleNative Normal;
    }
    [StructLayout(LayoutKind.Sequential)] private struct RectangleNative { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr window, ref Placement placement);
}
