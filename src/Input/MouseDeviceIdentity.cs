using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace CustomTouchpad;

public enum MouseSourceKind { Ambiguous, Touchpad, External, Unknown }
public sealed record RawDeviceIdentity(IntPtr Handle, string InstanceId, Guid ContainerId);

/// <summary>Compare physical device containers, not mouse speed, timing or display names.</summary>
public sealed class MouseDeviceIdentity
{
    private readonly Dictionary<IntPtr, RawDeviceIdentity> _cache = new();
    public void Forget(IntPtr device) => _cache.Remove(device);
    public MouseSourceKind Classify(IntPtr mouse, IntPtr touchpad)
        => Compare(Get(mouse), Get(touchpad));

    public static MouseSourceKind Compare(RawDeviceIdentity mouse, RawDeviceIdentity pad)
    {
        // A zero handle can be synthesized touchpad input; it is not proof of an external mouse.
        if (mouse.Handle == IntPtr.Zero || pad.Handle == IntPtr.Zero) return MouseSourceKind.Ambiguous;
        if (mouse.Handle == pad.Handle) return MouseSourceKind.Touchpad;
        if (mouse.ContainerId != Guid.Empty && pad.ContainerId != Guid.Empty)
            return mouse.ContainerId == pad.ContainerId ? MouseSourceKind.Touchpad : MouseSourceKind.External;
        if (mouse.InstanceId.Length != 0 && string.Equals(mouse.InstanceId, pad.InstanceId, StringComparison.OrdinalIgnoreCase))
            return MouseSourceKind.Touchpad;
        return MouseSourceKind.Unknown;
    }

    public RawDeviceIdentity Get(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return new(handle, "", Guid.Empty);
        if (_cache.TryGetValue(handle, out var cached)) return cached;
        var identity = Read(handle);
        _cache[handle] = identity;
        return identity;
    }

    private static RawDeviceIdentity Read(IntPtr handle)
    {
        uint length = 0;
        if (GetRawInputDeviceInfo(handle, 0x20000007, null, ref length) == uint.MaxValue || length == 0 || length > 32768)
            return new(handle, "", Guid.Empty);
        var path = new StringBuilder((int)length + 1);
        uint capacity = (uint)path.Capacity;
        if (GetRawInputDeviceInfo(handle, 0x20000007, path, ref capacity) == uint.MaxValue)
            return new(handle, "", Guid.Empty);
        string devicePath = path.ToString();
        if (devicePath.StartsWith(@"\??\", StringComparison.Ordinal)) devicePath = @"\\?\" + devicePath[4..];
        var instanceKey = new DevPropKey(new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"), 256);
        byte[] instanceBuffer = new byte[8192];
        uint bytes = (uint)instanceBuffer.Length;
        if (CM_Get_Device_Interface_Property(devicePath, ref instanceKey, out uint type, instanceBuffer, ref bytes, 0) != 0 || type != 0x12 || bytes > instanceBuffer.Length)
            return new(handle, "", Guid.Empty);
        string instance = Encoding.Unicode.GetString(instanceBuffer, 0, (int)bytes).TrimEnd('\0');
        if (CM_Locate_DevNode(out uint node, instance, 0) != 0) return new(handle, instance, Guid.Empty);
        var containerKey = new DevPropKey(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
        byte[] container = new byte[16]; bytes = 16;
        Guid id = CM_Get_DevNode_Property(node, ref containerKey, out type, container, ref bytes, 0) == 0 && type == 0x0d && bytes == 16
            ? new Guid(container) : Guid.Empty;
        return new(handle, instance, id);
    }

    [StructLayout(LayoutKind.Sequential)] private struct DevPropKey
    {
        public Guid Format; public uint Id;
        public DevPropKey(Guid format, uint id) { Format = format; Id = id; }
    }
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfo(IntPtr handle, uint command, StringBuilder? data, ref uint size);
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_PropertyW", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_Property(string path, ref DevPropKey key, out uint type, byte[] buffer, ref uint size, uint flags);
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNode(out uint node, string instance, uint flags);
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_Property(uint node, ref DevPropKey key, out uint type, byte[] buffer, ref uint size, uint flags);
}
