using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CustomTouchpad;

public interface ICursorCaptureBackend
{
    bool TryGetPosition(out Point point);
    bool TryGetClip(out Rectangle bounds);
    bool SetClip(Rectangle? bounds);
    Rectangle DesktopBounds { get; }
    bool IsInputDesktopCurrent { get; }
}

public sealed record CursorCaptureNotice(long Episode, string Reason, bool CancelContact);

/// <summary>Own a cursor restriction only for one live contact. No input injection or click swallowing.</summary>
public sealed class CursorCaptureController : IDisposable
{
    private readonly object _gate = new();
    private readonly ICursorCaptureBackend _backend;
    private readonly System.Threading.Timer? _watchdog;
    private bool _disposed, _contact, _captured, _yielded;
    private long _episode, _started, _lastReport;
    private Rectangle _owned;
    private Rectangle? _previous;
    public event Action<CursorCaptureNotice>? Notice;
    public int InactivityTimeoutMs { get; set; } = 750;
    public int MaximumCaptureMs { get; set; } = 15000;
    public bool IsCaptured { get { lock (_gate) return _captured; } }
    public long Episode { get { lock (_gate) return _episode; } }
    public string LastError { get; private set; } = "";
    public Func<bool>? ReassertDuringOwnActivity { get; set; }

    public CursorCaptureController(ICursorCaptureBackend backend, bool startWatchdog = false)
    {
        _backend = backend;
        if (startWatchdog) _watchdog = new System.Threading.Timer(_ => WatchdogTick(), null, 100, 100);
    }

    public bool Contact(bool down, long now, bool enabled = true)
    {
        CursorCaptureNotice? notice = null;
        bool result;
        lock (_gate)
        {
            if (_disposed) return false;
            if (!down || !enabled)
            {
                if (_contact) _episode++;
                _contact = _yielded = false;
                ReleaseCore();
                return false;
            }
            if (!_contact)
            {
                // A failed release must not overwrite the restriction we still own.
                ReleaseCore();
                if (_captured) return false;
                _episode++; _contact = true; _started = _lastReport = now;
                _yielded = false;
                if (!_backend.TryGetPosition(out var point) || !_backend.TryGetClip(out var previous))
                    notice = FailCore("cursor-state-unavailable");
                else
                {
                    _previous = previous == _backend.DesktopBounds ? null : previous;
                    _owned = new Rectangle(point.X, point.Y, 1, 1);
                    if (_backend.SetClip(_owned)) { _captured = true; LastError = ""; }
                    else notice = FailCore("cursor-capture-failed");
                }
            }
            else if (!_yielded && (now < _lastReport || now - _lastReport >= InactivityTimeoutMs || now - _started >= MaximumCaptureMs))
                notice = YieldCore("cursor-report-gap");
            else if (_captured && !_yielded && ReassertDuringOwnActivity?.Invoke() == true
                && _backend.TryGetClip(out var current) && current == _backend.DesktopBounds)
            {
                _backend.SetClip(_owned);
            }
            _lastReport = now;
            result = _captured && !_yielded;
        }
        Publish(notice);
        return result;
    }

    public void ExternalMouseActivity(bool sourceIsTouchpad, bool sourceKnown)
    {
        CursorCaptureNotice? notice = null;
        lock (_gate)
        {
            if (_disposed || !_captured || sourceIsTouchpad) return;
            // Unknown nonzero physical sources fail open too; never trap the user's escape device.
            notice = YieldCore(sourceKnown ? "external-mouse-priority" : "unknown-mouse-priority");
        }
        Publish(notice);
    }

    public void Tick(long now)
    {
        CursorCaptureNotice? notice = null;
        lock (_gate)
        {
            if (_disposed || !_captured) return;
            if (!_contact) { ReleaseCore(); return; }
            if (now < _lastReport || now - _lastReport >= InactivityTimeoutMs || now - _started >= MaximumCaptureMs)
                notice = YieldCore("cursor-watchdog-timeout");
            else if (!_backend.IsInputDesktopCurrent) notice = YieldCore("input-desktop-changed");
            else if (_backend.TryGetClip(out var current) && current != _owned)
            {
                if (current == _backend.DesktopBounds && ReassertDuringOwnActivity?.Invoke() == true && _backend.SetClip(_owned))
                {
                    // Windows cleared ClipCursor during our own macro's focus switch; re-pinned to _owned.
                }
                else
                {
                    _captured = false; _yielded = true; notice = new(_episode, "cursor-owner-changed", true);
                }
            }
        }
        Publish(notice);
    }

    public void Cancel()
    {
        lock (_gate) { _episode++; _contact = _yielded = false; ReleaseCore(); }
    }

    private void WatchdogTick()
    {
        try { Tick(Environment.TickCount64); }
        catch (Exception ex)
        {
            // Native/backend failures on the worker must never terminate the application.
            lock (_gate)
            {
                _yielded = true;
                try { ReleaseCore(); } catch { /* Keep ownership for the next release attempt. */ }
                LastError = "cursor-watchdog-error: " + ex.Message;
            }
        }
    }

    private CursorCaptureNotice FailCore(string reason)
    {
        _yielded = true; LastError = reason;
        return new(_episode, reason, true);
    }
    private CursorCaptureNotice YieldCore(string reason)
    {
        _yielded = true;
        ReleaseCore();
        return new(_episode, reason, true);
    }
    private void ReleaseCore()
    {
        if (!_captured) return;
        if (!_backend.TryGetClip(out var current)) { LastError = "cursor-release-state-unavailable"; return; }
        if (current != _owned) { _captured = false; return; }
        if (_backend.SetClip(_previous) || _backend.SetClip(null)) { _captured = false; LastError = ""; }
        else LastError = "cursor-release-failed";
    }
    private void Publish(CursorCaptureNotice? notice)
    {
        if (notice != null) Notice?.Invoke(notice);
    }
    public void Dispose()
    {
        _watchdog?.Dispose();
        lock (_gate) { ReleaseCore(); _disposed = true; _contact = false; _episode++; }
    }
}

public sealed class WindowsCursorCaptureBackend : ICursorCaptureBackend
{
    public Rectangle DesktopBounds => SystemInformation.VirtualScreen;
    public bool TryGetPosition(out Point point)
    {
        bool success = GetCursorPos(out var position); point = new Point(position.X, position.Y); return success;
    }
    public bool TryGetClip(out Rectangle bounds)
    {
        bool success = GetClipCursor(out var clip); bounds = Rectangle.FromLTRB(clip.Left, clip.Top, clip.Right, clip.Bottom); return success;
    }
    public bool SetClip(Rectangle? bounds)
    {
        if (!bounds.HasValue) return ClipCursor(IntPtr.Zero);
        var value = bounds.Value;
        var clip = new NativeRect { Left = value.Left, Top = value.Top, Right = value.Right, Bottom = value.Bottom };
        return ClipCursor(ref clip);
    }
    public bool IsInputDesktopCurrent
    {
        get
        {
            IntPtr input = Win32SharedNative.OpenInputDesktop(0, false, 1);
            if (input == IntPtr.Zero) return false;
            try { var name = DesktopName(input); return name != null && name == DesktopName(GetThreadDesktop(Win32SharedNative.GetCurrentThreadId())); }
            finally { Win32SharedNative.CloseDesktop(input); }
        }
    }
    private static string? DesktopName(IntPtr desktop)
    {
        var name = new StringBuilder(256);
        return GetUserObjectInformation(desktop, 2, name, 512, out _) ? name.ToString() : null;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetClipCursor(out NativeRect bounds);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ClipCursor(ref NativeRect bounds);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ClipCursor(IntPtr bounds);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetUserObjectInformationW")]
    private static extern bool GetUserObjectInformation(IntPtr obj, int index, StringBuilder buffer, uint bytes, out uint needed);
}
