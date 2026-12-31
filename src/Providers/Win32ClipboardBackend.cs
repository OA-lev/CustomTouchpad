using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

internal sealed class Win32ClipboardBackend : IClipboardBackend
{
    public const string FormatUnicodeText = "CF_UNICODETEXT";
    public const string FormatDib = "CF_DIB";
    public const string FormatDibV5 = "CF_DIBV5";
    public const string FormatPng = "PNG";
    public const string FormatHtml = "HTML Format";
    public const string FormatRtf = "Rich Text Format";
    public const string FormatFileList = "CF_HDROP";

    private const uint CF_DIB = 8;
    private const uint CF_UNICODETEXT = 13;
    private const uint CF_HDROP = 15;
    private const uint CF_DIBV5 = 17;
    private const uint GMEM_MOVEABLE = 0x0002;

    private const string PrivacyExclude = "ExcludeClipboardContentFromMonitorProcessing";
    private const string PrivacyIgnore = "Clipboard Viewer Ignore";
    private const string PrivacyHistory = "CanIncludeInClipboardHistory";

    private static readonly ConcurrentDictionary<string, uint> RegisteredFormats = new(StringComparer.OrdinalIgnoreCase);

    public uint SequenceNumber => Win32SharedNative.GetClipboardSequenceNumber();

    public IntPtr ForegroundWindow => Win32SharedNative.GetForegroundWindow();

    internal static bool IsOpenClipboardPrivate()
    {
        uint fmtExclude = GetFormatId(PrivacyExclude);
        uint fmtIgnore = GetFormatId(PrivacyIgnore);
        uint fmtHistory = GetFormatId(PrivacyHistory);

        if ((fmtExclude != 0 && NativeMethods.IsClipboardFormatAvailable(fmtExclude)) ||
            (fmtIgnore != 0 && NativeMethods.IsClipboardFormatAvailable(fmtIgnore)))
            return true;

        if (fmtHistory != 0 && NativeMethods.IsClipboardFormatAvailable(fmtHistory))
        {
            IntPtr hHistory = NativeMethods.GetClipboardData(fmtHistory);
            if (hHistory != IntPtr.Zero)
            {
                IntPtr pData = NativeMethods.GlobalLock(hHistory);
                if (pData != IntPtr.Zero)
                {
                    try
                    {
                        nuint sz = NativeMethods.GlobalSize(hHistory);
                        if (sz >= 4 && Marshal.ReadInt32(pData) == 0)
                            return true;
                    }
                    finally
                    {
                        NativeMethods.GlobalUnlock(hHistory);
                    }
                }
            }
        }

        return false;
    }

    internal static bool TryReadUnicodeTextRespectingPrivacy(out string? text, out bool isPrivate)
    {
        text = null;
        isPrivate = false;

        bool opened = false;
        for (int i = 0; i < 10; i++)
        {
            if (Win32SharedNative.OpenClipboard(IntPtr.Zero))
            {
                opened = true;
                break;
            }
            Thread.Sleep(30);
        }

        if (!opened)
            return false;

        try
        {
            if (IsOpenClipboardPrivate())
            {
                isPrivate = true;
                return true;
            }

            if (NativeMethods.IsClipboardFormatAvailable(CF_UNICODETEXT))
            {
                IntPtr hData = NativeMethods.GetClipboardData(CF_UNICODETEXT);
                if (hData != IntPtr.Zero)
                {
                    IntPtr pData = NativeMethods.GlobalLock(hData);
                    if (pData != IntPtr.Zero)
                    {
                        try
                        {
                            nuint sz = NativeMethods.GlobalSize(hData);
                            if (sz > 0 && sz <= (nuint)ClipboardSlotService.SlotLimitBytes)
                                text = Marshal.PtrToStringUni(pData);
                        }
                        finally
                        {
                            NativeMethods.GlobalUnlock(hData);
                        }
                    }
                }
            }

            return true;
        }
        finally
        {
            Win32SharedNative.CloseClipboard();
        }
    }

    public bool TryRead(out Dictionary<string, byte[]> formats, out string error)
    {
        formats = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        bool opened = false;
        for (int i = 0; i < 10; i++)
        {
            if (Win32SharedNative.OpenClipboard(IntPtr.Zero))
            {
                opened = true;
                break;
            }
            Thread.Sleep(30);
        }

        if (!opened)
        {
            error = "Could not open clipboard (another app may be using it).";
            return false;
        }

        try
        {
            if (IsOpenClipboardPrivate())
            {
                error = "This content is marked private (e.g. password manager); skipped.";
                return false;
            }

            string[] supported = { FormatUnicodeText, FormatDib, FormatDibV5, FormatPng, FormatHtml, FormatRtf, FormatFileList };
            bool skippedOversize = false;
            foreach (var key in supported)
            {
                uint fid = GetFormatId(key);
                if (fid == 0 || !NativeMethods.IsClipboardFormatAvailable(fid))
                    continue;

                IntPtr hData = NativeMethods.GetClipboardData(fid);
                if (hData == IntPtr.Zero)
                    continue;

                IntPtr pData = NativeMethods.GlobalLock(hData);
                if (pData == IntPtr.Zero)
                    continue;

                try
                {
                    nuint sz = NativeMethods.GlobalSize(hData);
                    if (sz > (nuint)ClipboardSlotService.SlotLimitBytes)
                    {
                        skippedOversize = true;
                    }
                    else if (sz > 0)
                    {
                        int len = (int)sz;
                        byte[] buffer = new byte[len];
                        Marshal.Copy(pData, buffer, 0, len);
                        formats[key] = buffer;
                    }
                }
                finally
                {
                    NativeMethods.GlobalUnlock(hData);
                }
            }

            if (formats.Count == 0)
            {
                error = skippedOversize
                    ? "Clipboard content exceeds the 32 MB limit."
                    : "No supported text or image on the clipboard.";
                return false;
            }

            error = "";
            return true;
        }
        finally
        {
            Win32SharedNative.CloseClipboard();
        }
    }

    public bool TryWrite(IReadOnlyDictionary<string, byte[]> formats, out string error) => TryWriteExpected(formats, null, out error);
    internal bool TryWriteExpected(IReadOnlyDictionary<string, byte[]> formats, uint? expected, out string error)
    {
        if (formats == null || formats.Count == 0 && !expected.HasValue)
        {
            error = "No clipboard format to write.";
            return false;
        }

        bool opened = false;
        for (int i = 0; i < 10; i++)
        {
            if (Win32SharedNative.OpenClipboard(IntPtr.Zero))
            {
                opened = true;
                break;
            }
            Thread.Sleep(30);
        }

        if (!opened)
        {
            error = "Could not open clipboard (another app may be using it).";
            return false;
        }

        try
        {
            if (expected.HasValue && SequenceNumber != expected.Value) { error = "Clipboard changed externally; not restored."; return false; }
            if (!Win32SharedNative.EmptyClipboard())
            {
                error = "Could not clear clipboard.";
                return false;
            }

            foreach (var kvp in formats)
            {
                uint fid = GetFormatId(kvp.Key);
                if (fid == 0)
                {
                    error = $"Unsupported clipboard format: {kvp.Key}";
                    return false;
                }

                byte[] bytes = kvp.Value;
                IntPtr hGlobal = NativeMethods.GlobalAlloc(GMEM_MOVEABLE, (nuint)bytes.Length);
                if (hGlobal == IntPtr.Zero)
                {
                    error = "Could not allocate clipboard memory.";
                    return false;
                }

                IntPtr pData = NativeMethods.GlobalLock(hGlobal);
                if (pData == IntPtr.Zero)
                {
                    NativeMethods.GlobalFree(hGlobal);
                    error = "Could not lock clipboard memory.";
                    return false;
                }

                Marshal.Copy(bytes, 0, pData, bytes.Length);
                NativeMethods.GlobalUnlock(hGlobal);

                IntPtr setRes = NativeMethods.SetClipboardData(fid, hGlobal);
                if (setRes == IntPtr.Zero)
                {
                    NativeMethods.GlobalFree(hGlobal);
                    error = $"Could not set clipboard format: {kvp.Key}";
                    return false;
                }
            }

            error = "";
            return true;
        }
        finally
        {
            Win32SharedNative.CloseClipboard();
        }
    }

    public bool SendCopy()
    {
        var inputs = new[]
        {
            NativeMethods.CreateKeyboardInput(NativeMethods.VK_CONTROL, keyUp: false),
            NativeMethods.CreateKeyboardInput(0x43 /* 'C' */, keyUp: false),
            NativeMethods.CreateKeyboardInput(0x43 /* 'C' */, keyUp: true),
            NativeMethods.CreateKeyboardInput(NativeMethods.VK_CONTROL, keyUp: true)
        };

        uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
        return sent == (uint)inputs.Length;
    }

    public bool SendPaste()
    {
        var inputs = new[]
        {
            NativeMethods.CreateKeyboardInput(NativeMethods.VK_CONTROL, keyUp: false),
            NativeMethods.CreateKeyboardInput(0x56 /* 'V' */, keyUp: false),
            NativeMethods.CreateKeyboardInput(0x56 /* 'V' */, keyUp: true),
            NativeMethods.CreateKeyboardInput(NativeMethods.VK_CONTROL, keyUp: true)
        };

        uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
        return sent == (uint)inputs.Length;
    }

    private static uint GetFormatId(string name)
    {
        return name switch
        {
            FormatUnicodeText => CF_UNICODETEXT,
            FormatDib => CF_DIB,
            FormatDibV5 => CF_DIBV5,
            FormatFileList => CF_HDROP,
            _ => RegisteredFormats.GetOrAdd(name, n => NativeMethods.RegisterClipboardFormat(n))
        };
    }

    private static class NativeMethods
    {
        public const uint INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const ushort VK_CONTROL = 0x11;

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

        public static INPUT CreateKeyboardInput(ushort vk, bool keyUp, bool extended = false)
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
        public static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern uint RegisterClipboardFormat(string lpszFormat);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern nuint GlobalSize(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr GlobalFree(IntPtr hMem);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, [MarshalAs(UnmanagedType.LPArray), In] INPUT[] pInputs, int cbSize);
    }
}
