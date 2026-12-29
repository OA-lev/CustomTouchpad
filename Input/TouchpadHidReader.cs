#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace CustomTouchpad
{
    public sealed class TouchpadContact
    {
        public int ContactId { get; }
        public PointF2D Point { get; }
        public bool IsTouching { get; }
        public bool IsConfident { get; }
        internal TouchpadContact(int id, PointF2D point, bool touching, bool confident)
        { ContactId = id; Point = point; IsTouching = touching; IsConfident = confident; }
    }

    public sealed class TouchpadReport
    {
        public IntPtr Device { get; }
        public IReadOnlyList<TouchpadContact> Contacts { get; }
        public int ContactCount { get; }
        public bool LeftButton { get; }
        public bool RightButton { get; }
        public bool HasButtonData { get; }
        public bool IsCompleteFrame { get; }
        internal TouchpadReport(IntPtr device, List<TouchpadContact> contacts, int count,
            bool left, bool right, bool hasButtons, bool complete)
        {
            Device = device; Contacts = contacts.AsReadOnly(); ContactCount = count;
            LeftButton = left; RightButton = right; HasButtonData = hasButtons; IsCompleteFrame = complete;
        }
    }

    /// <summary>
    /// Descriptor-based Windows Precision Touchpad reader. Supports both parallel and hybrid/serial
    /// multi-report contact frames (ContactCount > slots + ContactCount == 0 continuations by ScanTime).
    /// The caller must split every RAWHID packet into dwCount reports before calling this reader.
    /// </summary>
    public sealed class TouchpadHidReader : IDisposable
    {
        private const uint RidiPreparsedData = 0x20000005;
        private const int HidSuccess = 0x00110000;
        private const int CapabilitySize = 72;
        private readonly Dictionary<IntPtr, DeviceDescriptor> _devices = new Dictionary<IntPtr, DeviceDescriptor>();
        private readonly Dictionary<IntPtr, string> _unsupported = new Dictionary<IntPtr, string>();
        private readonly ushort[] _usageScratch = new ushort[64];
        private bool _disposed;

        public static bool TryInspectDevice(IntPtr device, out string description, out string error)
        {
            description = "";
            if (device == IntPtr.Zero) { error = "Invalid device."; return false; }
            if (!TryCreateDescriptor(device, out var descriptor, out error)) return false;
            using (descriptor)
                description = $"report={descriptor.ReportLength} bytes; contact reports={descriptor.Contacts.Count}; slots={string.Join(",", descriptor.Contacts.Select(pair => pair.Value.Count))}; aspect={descriptor.PhysicalAspect:F2}";
            return true;
        }

        // Another collection's input report (battery, vendor) is not a decode failure of the touch stream.
        public const string UnknownReportIdError = "Report ID not found in device descriptor.";

        public bool TryReadReport(IntPtr device, byte[] report, out TouchpadReport frame, out string error)
            => TryReadReport(device, report, report?.Length ?? 0, out frame, out error);

        public bool TryReadReport(IntPtr device, byte[] report, int reportLength, out TouchpadReport frame, out string error)
        {
            frame = new TouchpadReport(device, new List<TouchpadContact>(), 0, false, false, false, false);
            error = "";
            if (_disposed) { error = "HID reader is closed."; return false; }
            if (device == IntPtr.Zero || report == null || reportLength <= 0 || reportLength > report.Length || reportLength > 65535)
            { error = "Invalid device or HID report length."; return false; }
            if (!_devices.TryGetValue(device, out var descriptor))
            {
                if (_unsupported.TryGetValue(device, out error!)) return false;
                if (!TryCreateDescriptor(device, out descriptor, out error))
                { _unsupported[device] = error; return false; }
                _devices.Add(device, descriptor);
                MacroTrace.Info("driver", "hid.descriptor", "Touchpad HID descriptor loaded.", new
                {
                    reportLength = descriptor.ReportLength,
                    reportIds = descriptor.Contacts.Count,
                    slots = string.Join(",", descriptor.Contacts.Select(p => p.Value.Count)),
                    physicalAspect = Math.Round(descriptor.PhysicalAspect, 3),
                    hasScanTime = descriptor.ScanTimes.Count > 0
                });
            }
            if (reportLength != descriptor.ReportLength)
            { error = "HID report length does not match device descriptor."; return false; }
            byte reportId = report[0];
            if (!descriptor.ReportIds.Contains(reportId))
            { error = UnknownReportIdError; return false; }

            bool left = false, right = false, hasButtons = false;
            var btnCaps = descriptor.ButtonCaps;
            for (int i = 0; i < btnCaps.Count; i++)
            {
                var cap = btnCaps[i];
                if (cap.ReportId != reportId || cap.Page != 0x09 || (!cap.Contains(1) && !cap.Contains(2))) continue;
                if (!TryReadButtonPair(descriptor, report, (uint)reportLength, 0x09, cap.Link, 1, 2, out bool b1, out bool b2))
                { error = "Failed to decode HID button values."; return false; }
                hasButtons = true; left |= b1; right |= b2;
            }

            if (!descriptor.Contacts.TryGetValue(reportId, out var slots))
            {
                // A button-only/feature-related input report is not a contact lift.
                frame = new TouchpadReport(device, new List<TouchpadContact>(), 0, left, right, hasButtons, false);
                return true;
            }

            var contacts = new List<TouchpadContact>(slots.Count);
            int activeCount = 0;
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (!TryReadButtonPair(descriptor, report, (uint)reportLength, 0x0D, slot.Link, 0x42, 0x47, out bool tip, out bool confident))
                { error = "Failed to decode HID contact flags."; return false; }
                if (!TryReadValue(descriptor, report, (uint)reportLength, slot.Id, 0x51, out int id) ||
                    !TryReadValue(descriptor, report, (uint)reportLength, slot.X, 0x30, out int rawX) ||
                    !TryReadValue(descriptor, report, (uint)reportLength, slot.Y, 0x31, out int rawY))
                { error = "Failed to decode HID contact ID or coordinates."; return false; }
                if (!TryNormalizeCoordinate(rawX, slot.X.LogicalMin, slot.X.LogicalMax, TouchContactEngine.Width, out float x) ||
                    !TryNormalizeCoordinate(rawY, slot.Y.LogicalMin, slot.Y.LogicalMax, TouchContactEngine.Height, out float y))
                {
                    // Non-contact slots may carry undefined coordinates; never use them as active input.
                    if (tip) { error = "HID coordinate is outside the range reported by the device."; return false; }
                    x = y = 0;
                }
                if (tip) activeCount++;
                contacts.Add(new TouchpadContact(id, new PointF2D(x, y, id), tip, confident));
            }
            var countCap = descriptor.Counts[reportId];
            if (!TryReadValue(descriptor, report, (uint)reportLength, countCap, 0x54, out int count) || count < 0 || count > 32)
            { error = "Failed to decode or invalid HID contact count."; return false; }

            int scanTime = 0;
            bool hasScanTime = descriptor.ScanTimes.TryGetValue(reportId, out var scanCap)
                && TryReadValue(descriptor, report, (uint)reportLength, scanCap, 0x56, out scanTime);

            // Hibrit/seri çok-raporlu çerçeve birleştirme (3-5 parmaklı ELAN/ThinkPad raporları)
            if (count > slots.Count || (count == 0 && (descriptor.Hybrid.IsPending || activeCount > 0)))
            {
                if (!descriptor.Hybrid.TryAccumulate(device, contacts, count, slots.Count, hasScanTime ? scanTime : null, left, right, hasButtons, out frame, out error))
                    return false;
                return true;
            }
            descriptor.Hybrid.Reset();

            if (activeCount > count)
            { error = "Active contact count exceeds reported contact count."; return false; }
            if (HasDuplicateActiveId(contacts))
            { error = "Duplicate active contact ID in the same frame."; return false; }
            frame = new TouchpadReport(device, contacts, count, left, right, hasButtons, true);
            return true;
        }

        internal static bool HasDuplicateActiveId(List<TouchpadContact> contacts)
        {
            for (int i = 0; i < contacts.Count; i++)
            {
                if (!contacts[i].IsTouching) continue;
                int id = contacts[i].ContactId;
                for (int j = i + 1; j < contacts.Count; j++)
                    if (contacts[j].IsTouching && contacts[j].ContactId == id) return true;
            }
            return false;
        }

        public static bool TryNormalizeCoordinate(int value, int minimum, int maximum, float extent, out float normalized)
        {
            normalized = 0;
            if (maximum <= minimum || !float.IsFinite(extent) || extent <= 0 || value < minimum || value > maximum)
                return false;
            normalized = (float)(((double)value - minimum) / ((double)maximum - minimum) * extent);
            return float.IsFinite(normalized);
        }

        public void ForgetDevice(IntPtr device)
        {
            if (_devices.Remove(device, out var descriptor)) descriptor.Dispose();
            _unsupported.Remove(device);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var descriptor in _devices.Values) descriptor.Dispose();
            _devices.Clear(); _unsupported.Clear();
        }

        private static bool TryCreateDescriptor(IntPtr device, out DeviceDescriptor descriptor, out string error)
        {
            descriptor = null!; error = "";
            uint length = 0;
            if (GetRawInputDeviceInfo(device, RidiPreparsedData, IntPtr.Zero, ref length) == uint.MaxValue ||
                length == 0 || length > 1024 * 1024)
            { error = "Failed to retrieve device HID descriptor."; return false; }
            IntPtr data = Marshal.AllocHGlobal((int)length);
            bool transferOwnership = false;
            try
            {
                uint allocated = length;
                uint copied = GetRawInputDeviceInfo(device, RidiPreparsedData, data, ref length);
                if (copied == uint.MaxValue || copied == 0 || copied > allocated || length > allocated)
                { error = "Failed to read device HID descriptor."; return false; }
                byte[] caps = new byte[64];
                if (HidP_GetCaps(data, caps) != HidSuccess || U16(caps, 0) != 0x05 || U16(caps, 2) != 0x0D)
                { error = "This device is not a HID touchpad collection."; return false; }
                int reportLength = U16(caps, 4);
                ushort buttonCount = U16(caps, 46), valueCount = U16(caps, 48);
                if (reportLength < 2 || valueCount == 0 || valueCount > 1024 || buttonCount > 1024)
                { error = "HID capability count or report size is not supported."; return false; }
                if (!ReadCapabilities(data, valueCount, false, out var values) ||
                    !ReadCapabilities(data, buttonCount, true, out var buttons))
                { error = "Failed to parse HID capability list."; return false; }
                var candidate = new DeviceDescriptor(data, reportLength, values, buttons);
                foreach (var x in values.Where(c => c.Page == 1 && c.Contains(0x30)))
                {
                    var y = values.FirstOrDefault(c => c.ReportId == x.ReportId && c.Link == x.Link && c.Page == 1 && c.Contains(0x31));
                    var id = values.FirstOrDefault(c => c.ReportId == x.ReportId && c.Link == x.Link && c.Page == 0x0D && c.Contains(0x51));
                    bool tip = buttons.Any(c => c.ReportId == x.ReportId && c.Link == x.Link && c.Page == 0x0D && c.Contains(0x42));
                    bool confidence = buttons.Any(c => c.ReportId == x.ReportId && c.Link == x.Link && c.Page == 0x0D && c.Contains(0x47));
                    var count = values.FirstOrDefault(c => c.ReportId == x.ReportId && c.Page == 0x0D && c.Contains(0x54));
                    if (y == null || id == null || count == null || !tip || !confidence ||
                        !x.ScalarUsages || !y.ScalarUsages || !id.ScalarUsages || !count.ScalarUsages ||
                        !x.Absolute || !y.Absolute || x.LogicalMax <= x.LogicalMin || y.LogicalMax <= y.LogicalMin)
                    { error = "Complete HID frame with contact ID/count/confidence bit or absolute coordinates was not found."; return false; }
                    if (!candidate.Contacts.TryGetValue(x.ReportId, out var slots))
                        candidate.Contacts[x.ReportId] = slots = new List<ContactSlot>();
                    slots.Add(new ContactSlot(x.Link, x, y, id)); candidate.Counts[x.ReportId] = count;
                    if (candidate.PhysicalAspect <= 0 && x.PhysicalMax > x.PhysicalMin && y.PhysicalMax > y.PhysicalMin)
                    {
                        float phyW = (float)(x.PhysicalMax - x.PhysicalMin);
                        float phyH = (float)(y.PhysicalMax - y.PhysicalMin);
                        if (phyW > 0 && phyH > 0) candidate.PhysicalAspect = phyW / phyH;
                    }
                    var scanTime = values.FirstOrDefault(c => c.ReportId == x.ReportId && c.Page == 0x0D && c.Contains(0x56) && c.ScalarUsages);
                    if (scanTime != null) candidate.ScanTimes[x.ReportId] = scanTime;
                }
                if (candidate.PhysicalAspect <= 0) candidate.PhysicalAspect = TouchContactEngine.Width / TouchContactEngine.Height;
                if (candidate.Contacts.Count == 0)
                { error = "Supported absolute touchpad contact fields were not found."; return false; }
                descriptor = candidate; transferOwnership = true; return true;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is OverflowException || ex is ExternalException)
            { error = "Invalid HID descriptor: " + ex.Message; return false; }
            finally { if (!transferOwnership) Marshal.FreeHGlobal(data); }
        }

        private static bool ReadCapabilities(IntPtr data, ushort count, bool buttons, out List<Capability> result)
        {
            result = new List<Capability>();
            if (count == 0) return true;
            IntPtr buffer = Marshal.AllocHGlobal(count * CapabilitySize);
            try
            {
                ushort actual = count;
                int status = buttons ? HidP_GetButtonCaps(0, buffer, ref actual, data) : HidP_GetValueCaps(0, buffer, ref actual, data);
                if (status != HidSuccess || actual > count) return false;
                byte[] bytes = new byte[actual * CapabilitySize]; Marshal.Copy(buffer, bytes, 0, bytes.Length);
                for (int i = 0; i < actual; i++) result.Add(new Capability(bytes, i * CapabilitySize, buttons));
                return true;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private bool TryReadButtonPair(DeviceDescriptor descriptor, byte[] report, uint reportLength, ushort page, ushort link, ushort usageA, ushort usageB, out bool hasA, out bool hasB)
        {
            hasA = false; hasB = false;
            uint count = (uint)_usageScratch.Length;
            if (HidP_GetUsages(0, page, link, _usageScratch, ref count, descriptor.Data, report, reportLength) != HidSuccess || count > _usageScratch.Length)
                return false;
            for (int i = 0; i < count; i++)
            {
                ushort u = _usageScratch[i];
                if (u == usageA) hasA = true;
                else if (u == usageB) hasB = true;
            }
            return true;
        }

        private static bool TryReadValue(DeviceDescriptor descriptor, byte[] report, uint reportLength, Capability cap, ushort usage, out int value)
        {
            value = 0;
            if (HidP_GetUsageValue(0, cap.Page, cap.Link, usage, out uint raw, descriptor.Data, report, reportLength) != HidSuccess)
                return false;
            if (cap.Bits < 1 || cap.Bits > 32) return false;
            if (cap.LogicalMin < 0 && cap.Bits < 32 && (raw & (1u << (cap.Bits - 1))) != 0)
                raw |= uint.MaxValue << cap.Bits;
            value = unchecked((int)raw);
            return value >= cap.LogicalMin && value <= cap.LogicalMax;
        }

        private static ushort U16(byte[] bytes, int offset) => BitConverter.ToUInt16(bytes, offset);
        private sealed class Capability
        {
            public ushort Page { get; }
            public byte ReportId { get; }
            public ushort Link { get; }
            public ushort MinimumUsage { get; }
            public ushort MaximumUsage { get; }
            public int LogicalMin { get; }
            public int LogicalMax { get; }
            public int UnitsExp { get; }
            public int Units { get; }
            public int PhysicalMin { get; }
            public int PhysicalMax { get; }
            public ushort Bits { get; }
            public bool Absolute { get; }
            public bool ScalarUsages { get; }
            public bool Contains(ushort usage) => usage >= MinimumUsage && usage <= MaximumUsage;
            public Capability(byte[] bytes, int offset, bool button)
            {
                Page = U16(bytes, offset); ReportId = bytes[offset + 2]; Link = U16(bytes, offset + 6);
                bool range = bytes[offset + 12] != 0; Absolute = bytes[offset + 15] != 0;
                MinimumUsage = U16(bytes, offset + 56); MaximumUsage = range ? U16(bytes, offset + 58) : MinimumUsage;
                if (!button)
                {
                    Bits = U16(bytes, offset + 18);
                    ushort reportCount = U16(bytes, offset + 20);
                    UnitsExp = BitConverter.ToInt32(bytes, offset + 32);
                    Units = BitConverter.ToInt32(bytes, offset + 36);
                    LogicalMin = BitConverter.ToInt32(bytes, offset + 40); LogicalMax = BitConverter.ToInt32(bytes, offset + 44);
                    PhysicalMin = BitConverter.ToInt32(bytes, offset + 48); PhysicalMax = BitConverter.ToInt32(bytes, offset + 52);
                    ScalarUsages = reportCount == 1 || (range && reportCount == MaximumUsage - MinimumUsage + 1);
                }
            }
        }

        private sealed class ContactSlot
        {
            public ushort Link { get; }
            public Capability X { get; }
            public Capability Y { get; }
            public Capability Id { get; }
            public ContactSlot(ushort link, Capability x, Capability y, Capability id)
            { Link = link; X = x; Y = y; Id = id; }
        }

        private sealed class DeviceDescriptor : IDisposable
        {
            public IntPtr Data { get; private set; }
            public int ReportLength { get; }
            public float PhysicalAspect { get; set; }
            public List<Capability> ButtonCaps { get; }
            public HashSet<byte> ReportIds { get; }
            public Dictionary<byte, List<ContactSlot>> Contacts { get; } = new Dictionary<byte, List<ContactSlot>>();
            public Dictionary<byte, Capability> Counts { get; } = new Dictionary<byte, Capability>();
            public Dictionary<byte, Capability> ScanTimes { get; } = new Dictionary<byte, Capability>();
            public HybridFrameAssembler Hybrid { get; } = new HybridFrameAssembler();
            public DeviceDescriptor(IntPtr data, int length, List<Capability> values, List<Capability> buttons)
            { Data = data; ReportLength = length; ButtonCaps = buttons; ReportIds = new HashSet<byte>(values.Concat(buttons).Select(c => c.ReportId)); }
            public void Dispose() { if (Data != IntPtr.Zero) { Marshal.FreeHGlobal(Data); Data = IntPtr.Zero; } }
        }

        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", SetLastError = true)]
        private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsedData, [Out] byte[] caps);
        [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int reportType, IntPtr caps, ref ushort count, IntPtr preparsedData);
        [DllImport("hid.dll")] private static extern int HidP_GetButtonCaps(int reportType, IntPtr caps, ref ushort count, IntPtr preparsedData);
        [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(int reportType, ushort page, ushort link, ushort usage, out uint value, IntPtr preparsedData, byte[] report, uint length);
        [DllImport("hid.dll")] private static extern int HidP_GetUsages(int reportType, ushort page, ushort link, [Out] ushort[] usages, ref uint count, IntPtr preparsedData, byte[] report, uint length);
    }
}
