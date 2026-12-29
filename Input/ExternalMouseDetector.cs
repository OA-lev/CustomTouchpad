#nullable enable
using System;
using System.Runtime.InteropServices;

namespace CustomTouchpad;

internal static class ExternalMouseDetector
{
    private const uint RimTypeMouse = 0;
    private const uint RidiDeviceName = 0x20000007;

    private static readonly string[] ExcludedDeviceMarkers =
    {
        "RDP_MOU",
        "ROOT#RDP",
        "SYNA",
        "SYNAPTICS",
        "VID_06CB",
        "VID_04F3",
        "ELAN",
        "ALPS",
        "MSFT0001",
        "MSFT0002",
        "MSFT0004",
        "TPD",
        "TOUCHPAD",
        "I2C",
        "PS2",
        "ACPI"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICELIST
    {
        public IntPtr hDevice;
        public uint dwType;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(
        [Out] RAWINPUTDEVICELIST[]? pRawInputDeviceList,
        ref uint puiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfoW(
        IntPtr hDevice,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize);

    internal static bool IsLikelyExternalMouseDeviceName(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return false;
        string upper = deviceName.ToUpperInvariant();
        foreach (string marker in ExcludedDeviceMarkers)
        {
            if (upper.Contains(marker, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    internal static bool IsExternalMouseConnected()
    {
        try
        {
            uint cbSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            uint count = 0;
            if (GetRawInputDeviceList(null, ref count, cbSize) != 0 || count == 0)
                return false;

            var list = new RAWINPUTDEVICELIST[count];
            uint fetched = GetRawInputDeviceList(list, ref count, cbSize);
            if (fetched == uint.MaxValue)
                return true;

            int len = (int)Math.Min(fetched, (uint)list.Length);
            for (int i = 0; i < len; i++)
            {
                if (list[i].dwType != RimTypeMouse || list[i].hDevice == IntPtr.Zero)
                    continue;
                string? name = TryGetDeviceName(list[i].hDevice);
                if (IsLikelyExternalMouseDeviceName(name))
                    return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MacroTrace.Limited("input", "external-mouse-detect", "Could not inspect raw input mouse devices.", error: ex);
            return true;
        }
    }

    private static string? TryGetDeviceName(IntPtr hDevice)
    {
        uint charCount = 0;
        if (GetRawInputDeviceInfoW(hDevice, RidiDeviceName, IntPtr.Zero, ref charCount) == uint.MaxValue || charCount == 0)
            return null;

        uint allocBytes = checked((charCount + 1) * 2);
        IntPtr buffer = Marshal.AllocHGlobal((int)allocBytes);
        try
        {
            uint read = GetRawInputDeviceInfoW(hDevice, RidiDeviceName, buffer, ref charCount);
            if (read == uint.MaxValue || read == 0)
                return null;
            int safeChars = (int)Math.Min(read, charCount);
            return Marshal.PtrToStringUni(buffer, safeChars)?.TrimEnd('\0');
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
