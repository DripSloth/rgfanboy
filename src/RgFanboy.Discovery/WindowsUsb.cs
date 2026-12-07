using System.Runtime.InteropServices;
using System.Text;

namespace RGfanboy.Discovery;

internal static class WindowsUsb
{
    private const int Success = 0;
    private const int NoSuchDevNode = 0x0D;
    private const int BufferSmall = 0x1A;
    private const int NoSuchValue = 0x25;
    private const uint FilterEnumerator = 0x01;
    private const uint FilterPresent = 0x100;
    private const uint StringProperty = 0x12;

    private static readonly Guid DeviceProperties = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    private static readonly PropertyKey Description = new(DeviceProperties, 2);
    private static readonly PropertyKey Service = new(DeviceProperties, 6);
    private static readonly PropertyKey FriendlyName = new(DeviceProperties, 14);
    private static readonly PropertyKey BusDescription = new(new Guid("540B947E-8B40-45BC-A8A2-6A0B894CBDA2"), 4);

    internal static IReadOnlyList<UsbDevice> Read()
    {
        var devices = new List<UsbDevice>();
        foreach (string instance in ReadInstanceIds())
        {
            string? hardwareId = UsbDevice.HardwareIdFrom(instance);
            if (hardwareId is null)
                continue;

            int result = CM_Locate_DevNodeW(out uint device, instance, 0);
            if (result == NoSuchDevNode)
                continue;

            Check(result, "locating a USB device");
            string description = ReadString(device, BusDescription) ??
                                 ReadString(device, FriendlyName) ??
                                 ReadString(device, Description) ?? "(unavailable)";
            devices.Add(new UsbDevice(hardwareId, ReadString(device, Service) ?? "(none)", description));
        }

        return devices.OrderBy(device => device.HardwareId, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static IEnumerable<string> ReadPresentHardwareIds() =>
        ReadInstanceIds().Select(UsbDevice.HardwareIdFrom).OfType<string>();

    private static string[] ReadInstanceIds()
    {
        const string enumerator = "USB";
        const uint flags = FilterEnumerator | FilterPresent;

        // The list can grow between the size query and the read.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Check(CM_Get_Device_ID_List_SizeW(out uint size, enumerator, flags), "sizing the USB device list");
            var buffer = new char[size];
            int result = CM_Get_Device_ID_ListW(enumerator, buffer, size, flags);
            if (result == BufferSmall)
                continue;

            Check(result, "reading the USB device list");
            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        throw new InvalidOperationException("The USB device list kept changing. Run discovery again.");
    }

    private static string? ReadString(uint device, PropertyKey key)
    {
        uint size = 0;
        int result = CM_Get_DevNode_PropertyW(device, in key, out _, null, ref size, 0);
        if (result is NoSuchValue or NoSuchDevNode || result == Success && size == 0)
            return null;

        if (result != BufferSmall)
            Check(result, "sizing a USB device property");

        var buffer = new byte[size];
        result = CM_Get_DevNode_PropertyW(device, in key, out uint type, buffer, ref size, 0);
        if (result is NoSuchValue or NoSuchDevNode)
            return null;

        Check(result, "reading a USB device property");
        return type == StringProperty && size > sizeof(char)
            ? Encoding.Unicode.GetString(buffer, 0, checked((int)size)).TrimEnd('\0')
            : null;
    }

    private static void Check(int result, string operation)
    {
        if (result != Success)
            throw new InvalidOperationException($"Windows PnP error 0x{result:X} while {operation}.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PropertyKey(Guid category, uint id)
    {
        private readonly Guid formatId = category;
        private readonly uint propertyId = id;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint size, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CM_Locate_DevNodeW(out uint device, string instance, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CM_Get_DevNode_PropertyW(
        uint device, in PropertyKey key, out uint type, [Out] byte[]? buffer, ref uint size, uint flags);
}
