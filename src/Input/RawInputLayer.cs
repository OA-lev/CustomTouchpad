using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

public sealed class InputLayer : NativeWindow, IDisposable
{
    private readonly TouchpadHidReader _reader = new();
    private IntPtr _rawBufferPtr;
    private int _rawBufferCap;
    private byte[] _reportScratch = Array.Empty<byte>();
    private bool _disposed;
    private string _lastError = "";
    private long _lastTraceError = long.MinValue / 2;
    private const int EmergencyHotkey = 0x4354;
    private const int ClipboardEscHotkey = 0x4355;
    private const int WmClipboardUpdate = 0x031D;
    private bool _clipboardEscRegistered;
    private bool _clipboardListenerRegistered;
    private readonly uint _showMessage;
    public bool EmergencyHotkeyAvailable { get; }
    public event Action<TouchpadReport>? ReportReceived;
    public event Action<IntPtr>? MouseActivity;
    public event Action<int, int>? RawMouseDelta;
    public event Action<IntPtr>? DeviceRemoved;
    public event Action? ClipboardUpdated;
    public event Action<string>? Status;

    public InputLayer(IntPtr targetHwnd, uint showMessage)
    {
        AssignHandle(targetHwnd);
        _showMessage = showMessage;
        var devices = new[] { new Win32.RAWINPUTDEVICE {
            usUsagePage = 0x0d, usUsage = 0x05, dwFlags = 0x00000100 | 0x00002000, hwndTarget = Handle },
            new Win32.RAWINPUTDEVICE { usUsagePage = 1, usUsage = 2, dwFlags = 0x00000100 | 0x00002000, hwndTarget = Handle } };
        if (!Win32.RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<Win32.RAWINPUTDEVICE>()))
        { ReleaseHandle(); throw new Win32Exception(Marshal.GetLastWin32Error(), "Touchpad ham giriş kaydı başarısız."); }
        EmergencyHotkeyAvailable = RegisterHotKey(Handle, EmergencyHotkey, 0x0001 | 0x0002 | 0x4000, 0x1b);
        if (!EmergencyHotkeyAvailable)
            Program.SetStatus("Acil durdurma kısayolu başka uygulamada kullanılıyor; bildirim alanından duraklatabilirsiniz.");
    }

    protected override void WndProc(ref Message message)
    {
        try
        {
            if (message.Msg == Win32.WM_INPUT) ReadInput(message.LParam);
            else if (message.Msg == 0x00fe && message.WParam.ToInt32() == 2)
            { _reader.ForgetDevice(message.LParam); DeviceRemoved?.Invoke(message.LParam); }
            else if (message.Msg == 0x0312 && message.WParam.ToInt32() == EmergencyHotkey)
                Program.TriggerEmergencyStop();
            else if (message.Msg == 0x0312 && message.WParam.ToInt32() == ClipboardEscHotkey)
                ClipboardLayer.Close("Esc");
            else if (message.Msg == WmClipboardUpdate)
                ClipboardUpdated?.Invoke();
            else if (_showMessage != 0 && (uint)message.Msg == _showMessage) Program.ShowSettings();
        }
        catch (Exception ex) { ReportError("Giriş iptal edildi: " + ex.Message); Program.CancelInput("input-error"); }
        finally { base.WndProc(ref message); }
    }

    private void ReadInput(IntPtr handle)
    {
        uint size = 0, headerSize = (uint)Marshal.SizeOf<Win32.RAWINPUTHEADER>();
        if (Win32.GetRawInputData(handle, Win32.RID_INPUT, IntPtr.Zero, ref size, headerSize) == uint.MaxValue)
        { ReportError("Ham giriş boyutu okunamadı."); return; }
        if (size < headerSize + 8 || size > 1024 * 1024) return;
        uint allocationSize = size;
        if (_rawBufferPtr == IntPtr.Zero || _rawBufferCap < allocationSize)
        {
            if (_rawBufferPtr != IntPtr.Zero) Marshal.FreeHGlobal(_rawBufferPtr);
            int nextCap = Math.Max(checked((int)allocationSize), 512);
            _rawBufferPtr = Marshal.AllocHGlobal(nextCap);
            _rawBufferCap = nextCap;
        }
        IntPtr buffer = _rawBufferPtr;
        {
            uint copied = Win32.GetRawInputData(handle, Win32.RID_INPUT, buffer, ref size, headerSize);
            if (copied == uint.MaxValue || copied < headerSize + 8 || copied > allocationSize || size > allocationSize) return;
            var header = Marshal.PtrToStructure<Win32.RAWINPUTHEADER>(buffer);
            IntPtr payload = IntPtr.Add(buffer, checked((int)headerSize));
            if (header.dwType == Win32.RIM_TYPEMOUSE)
            {
                if (copied < headerSize + Marshal.SizeOf<Win32.RAWMOUSE>()) return;
                var mouse = Marshal.PtrToStructure<Win32.RAWMOUSE>(payload);
                if (mouse.usButtonFlags != 0 && DeviceTrace.Enabled) DeviceTrace.Event("rawmouse", new { dev = header.hDevice.ToInt64() & 0xffff, buttons = mouse.usButtonFlags });
                if (mouse.lLastX != 0 || mouse.lLastY != 0 || mouse.usButtonFlags != 0)
                    MouseActivity?.Invoke(header.hDevice);
                if ((mouse.usFlags & 1) == 0 && (mouse.lLastX != 0 || mouse.lLastY != 0))
                    RawMouseDelta?.Invoke(mouse.lLastX, mouse.lLastY);
                return;
            }
            if (header.dwType != Win32.RIM_TYPEHID || header.hDevice == IntPtr.Zero) return;
            var hid = Marshal.PtrToStructure<Win32.RAWHID>(payload);
            ulong bytes = (ulong)hid.dwSizeHid * hid.dwCount;
            if (hid.dwSizeHid == 0 || hid.dwSizeHid > 4096 || hid.dwCount == 0 || hid.dwCount > 512 || bytes > copied - headerSize - 8) return;
            int reportLen = checked((int)hid.dwSizeHid);
            if (_reportScratch.Length < reportLen)
                _reportScratch = new byte[Math.Max(reportLen, 64)];
            for (int index = 0; index < hid.dwCount; index++)
            {
                Marshal.Copy(IntPtr.Add(payload, checked(8 + index * reportLen)), _reportScratch, 0, reportLen);
                if (_reader.TryReadReport(header.hDevice, _reportScratch, reportLen, out var frame, out string error))
                    ReportReceived?.Invoke(frame);
                else if (error == TouchpadHidReader.UnknownReportIdError) continue;
                else { Program.CancelInput("hid-decode-error"); ReportError(error); }
            }
        }
    }

    private void ReportError(string error)
    {
        long now = Environment.TickCount64;
        if (now - _lastTraceError >= 1000) { _lastTraceError = now; MacroTrace.Warn("driver", "hid-decode", error); }
        if (error == _lastError) return;
        _lastError = error;
        Status?.Invoke(error);
    }
    public void SetClipboardEscHotkey(bool enabled)
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        if (enabled && !_clipboardEscRegistered)
        {
            _clipboardEscRegistered = RegisterHotKey(Handle, ClipboardEscHotkey, 0x4000, 0x1b);
            if (!_clipboardEscRegistered)
            {
                MacroTrace.Warn("clipboard", "esc-hotkey.failed", "Could not register global Esc hotkey for Clipboard Mode (another app may hold it).");
                Program.SetStatus("Clipboard Mode: Esc hotkey is in use by another app; use 3-finger tap or toggle to exit.");
            }
        }
        else if (!enabled && _clipboardEscRegistered)
        {
            UnregisterHotKey(Handle, ClipboardEscHotkey);
            _clipboardEscRegistered = false;
        }
    }

    public void SetClipboardListener(bool enabled)
    {
        if (_disposed || Handle == IntPtr.Zero) return;
        if (enabled && !_clipboardListenerRegistered)
        {
            _clipboardListenerRegistered = AddClipboardFormatListener(Handle);
            if (!_clipboardListenerRegistered)
                MacroTrace.Warn("clipboard", "listener.failed", "AddClipboardFormatListener failed.");
        }
        else if (!enabled && _clipboardListenerRegistered)
        {
            RemoveClipboardFormatListener(Handle);
            _clipboardListenerRegistered = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_clipboardListenerRegistered)
        {
            RemoveClipboardFormatListener(Handle);
            _clipboardListenerRegistered = false;
        }
        if (_clipboardEscRegistered)
        {
            UnregisterHotKey(Handle, ClipboardEscHotkey);
            _clipboardEscRegistered = false;
        }
        UnregisterHotKey(Handle, EmergencyHotkey);
        var devices = new[] { new Win32.RAWINPUTDEVICE { usUsagePage = 0x0d, usUsage = 0x05, dwFlags = 1, hwndTarget = IntPtr.Zero },
            new Win32.RAWINPUTDEVICE { usUsagePage = 1, usUsage = 2, dwFlags = 1, hwndTarget = IntPtr.Zero } };
        Win32.RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<Win32.RAWINPUTDEVICE>());
        _reader.Dispose();
        if (_rawBufferPtr != IntPtr.Zero) { Marshal.FreeHGlobal(_rawBufferPtr); _rawBufferPtr = IntPtr.Zero; _rawBufferCap = 0; }
        ReleaseHandle();
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
