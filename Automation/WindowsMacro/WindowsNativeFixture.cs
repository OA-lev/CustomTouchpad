using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CustomTouchpad;

// A deliberately owned external Win32 test application. Never opens user documents or profiles.
internal static class WindowsNativeFixture
{
    private const string ClassName = "CustomTouchpad.NativeFixture";
    private static readonly WindowProc Handler = WndProc;
    private static IntPtr _window, _status, _edit, _check, _list, _range;
    private static string _closeSignal = "", _folder = "", _lastState = "";

    public static int Run(string directory)
    {
        string folder = Path.GetFullPath(directory); Directory.CreateDirectory(folder);
        _folder = folder;
        _closeSignal = Path.Combine(folder, "close.signal");
        if (File.Exists(_closeSignal)) throw new InvalidOperationException("Bu fixture klasörü daha önce kapatılmış; yeni klasör seçin.");
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        var common = new InitCommonControlsData { Size = Marshal.SizeOf<InitCommonControlsData>(), Classes = 0x00000004 };
        InitCommonControlsEx(ref common);
        IntPtr instance = GetModuleHandle(null);
        var definition = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>(), Instance = instance,
            Procedure = Marshal.GetFunctionPointerForDelegate(Handler), ClassName = ClassName, Background = new IntPtr(6) };
        if (RegisterClassEx(ref definition) == 0) throw new System.ComponentModel.Win32Exception();
        string title = "Windows native fixture • " + Path.GetFileName(folder);
        _window = CreateWindowEx(0, ClassName, title, 0x00CF0000 | 0x10000000, 30, 30, 560, 470,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_window == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        using var process = Process.GetCurrentProcess();
        var target = new WindowsWindowTarget(_window.ToInt64(), process.Id, process.StartTime.ToUniversalTime().Ticks,
            process.MainModule!.FileName!, ClassName, title) { FrameworkId = "Win32", Technology = "Win32 native test fixture" };
        File.WriteAllText(Path.Combine(folder, "fixture.json"), JsonSerializer.Serialize(target, new JsonSerializerOptions { WriteIndented = true }));
        WriteState();
        SetTimer(_window, new UIntPtr(1), 120, IntPtr.Zero);
        while (GetMessage(out Message message, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref message); DispatchMessage(ref message); }
        UnregisterClass(ClassName, instance);
        GC.KeepAlive(Handler);
        return 0;
    }

    private static IntPtr WndProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case 0x0001: // WM_CREATE
                const uint child = 0x40000000 | 0x10000000;
                IntPtr instance = GetModuleHandle(null);
                IntPtr Add(string cls, string text, uint style, int x, int y, int width, int height, int id)
                    => CreateWindowEx(0, cls, text, child | style, x, y, width, height, window, new IntPtr(id), instance, IntPtr.Zero);
                Add("STATIC", "Native text", 0, 18, 16, 460, 22, 201);
                _edit = Add("EDIT", "native-start", 0x00800000 | 0x00200000 | 0x0004 | 0x0040, 18, 44, 490, 90, 101);
                Add("BUTTON", "Apply", 0x00010000, 18, 148, 130, 32, 102);
                _check = Add("BUTTON", "Enable option", 0x00010000 | 0x0003, 170, 148, 220, 32, 103);
                _list = Add("LISTBOX", "Options", 0x00800000 | 0x0001, 18, 198, 210, 100, 104);
                SendMessageText(_list, 0x0180, IntPtr.Zero, "alpha"); SendMessageText(_list, 0x0180, IntPtr.Zero, "beta");
                _range = Add("msctls_trackbar32", "Native range", 0x0001, 245, 205, 260, 55, 105);
                SendMessageScalar(_range, 0x0406, new IntPtr(1), new IntPtr(100 << 16));
                SendMessageScalar(_range, 0x0405, new IntPtr(1), new IntPtr(30));
                _status = Add("STATIC", "native-idle", 0, 18, 325, 490, 32, 200);
                return IntPtr.Zero;
            case 0x0111: // WM_COMMAND
                if ((wParam.ToInt64() & 0xFFFF) == 102)
                    SendMessageText(_status, 0x000C, IntPtr.Zero, "native-clicked");
                return IntPtr.Zero;
            case 0x0113: // WM_TIMER
                if (File.Exists(_closeSignal)) DestroyWindow(window);
                else WriteState();
                return IntPtr.Zero;
            case 0x0002: PostQuitMessage(0); return IntPtr.Zero;
        }
        return DefWindowProc(window, message, wParam, lParam);
    }

    private static void WriteState()
    {
        string Text(IntPtr control) {
            var buffer = new StringBuilder(Math.Clamp(GetWindowTextLength(control) + 2, 2, 140000));
            GetWindowText(control, buffer, buffer.Capacity); return buffer.ToString();
        }
        string state = JsonSerializer.Serialize(new {
            text = Text(_edit), status = Text(_status), check = SendMessageScalar(_check, 0x00F0, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero,
            selection = SendMessageScalar(_list, 0x0188, IntPtr.Zero, IntPtr.Zero).ToInt64(),
            value = SendMessageScalar(_range, 0x0400, IntPtr.Zero, IntPtr.Zero).ToInt64()
        });
        if (state == _lastState) return;
        try {
            string temp = Path.Combine(_folder, "state.tmp"); File.WriteAllText(temp, state);
            File.Move(temp, Path.Combine(_folder, "state.json"), true); _lastState = state;
        } catch (IOException) { /* The bounded parent may be reading; the next timer publishes the same owned state. */ }
    }

    private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size, Style; public IntPtr Procedure; public int ClassExtra, WindowExtra; public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName; public string ClassName; public IntPtr SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct InitCommonControlsData { public int Size; public uint Classes; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Message { public IntPtr Hwnd; public uint Id; public UIntPtr WParam; public IntPtr LParam; public uint Time; public Point Point; public uint Private; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("comctl32.dll")] private static extern bool InitCommonControlsEx(ref InitCommonControlsData value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WindowClass value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClass(string name, IntPtr instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint extended, string cls, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder value, int count);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, IntPtr window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Message message);
    [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr window, UIntPtr id, uint interval, IntPtr timer);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageText(IntPtr window, uint message, IntPtr wp, string text);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessageScalar(IntPtr window, uint message, IntPtr wp, IntPtr lp);
}
