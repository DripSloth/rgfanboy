using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RgFanboy.Discovery;

internal sealed record HidCollection(ushort Vendor, ushort Product, ushort Version, string Name,
    ushort UsagePage, ushort Usage, ushort InputLength, ushort OutputLength, ushort FeatureLength);

internal static class WindowsHid
{
    internal const uint ReadAccess = 0x80000000;
    internal const uint WriteAccess = 0x40000000;
    internal const uint Shared = 3;
    internal const uint Overlapped = 0x40000000;

    internal static (string Path, HidCollection Info) Find(ushort vendor, ushort product,
        string name, ushort usagePage, ushort usage)
    {
        string id = $"#VID_{vendor:X4}&PID_{product:X4}";
        HidD_GetHidGuid(out Guid category);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Check(CM_Get_Device_Interface_List_SizeW(out uint size, in category, null, 0));
            var paths = new char[size];
            int result = CM_Get_Device_Interface_ListW(in category, null, paths, size, 0);
            if (result == 0x1A)
                continue;
            Check(result);

            var matches = new List<(string Path, HidCollection Info)>();
            foreach (string path in new string(paths).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!path.Contains(id + "#", StringComparison.OrdinalIgnoreCase) &&
                    !path.Contains(id + "&", StringComparison.OrdinalIgnoreCase))
                    continue;
                using var handle = Open(path, 0, Shared, 0, name);
                var info = Describe(handle);
                if (info.Vendor == vendor && info.Product == product && info.Name == name &&
                    info.UsagePage == usagePage && info.Usage == usage)
                    matches.Add((path, info));
            }
            return matches.Count switch
            {
                1 => matches[0],
                0 => throw new InvalidOperationException($"The {name} HID collection ({vendor:X4}:{product:X4}) was not found."),
                _ => throw new InvalidOperationException($"More than one matching {name} HID collection was found.")
            };
        }
        throw new InvalidOperationException("The HID device list kept changing. Try again.");
    }

    internal static SafeFileHandle Open(string path, uint access, uint share, uint flags, string name)
    {
        var handle = CreateFileW(path, access, share, 0, 3, flags, 0);
        if (!handle.IsInvalid)
            return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(error, $"Could not open {name} (Win32 {error}). If another app is controlling it, close that app and retry.");
    }

    internal static HidCollection Describe(SafeFileHandle handle)
    {
        var attributes = new HidAttributes { Size = Marshal.SizeOf<HidAttributes>() };
        var name = new char[128];
        if (!HidD_GetAttributes(handle, ref attributes) ||
            !HidD_GetProductString(handle, name, (uint)(name.Length * sizeof(char))) ||
            !HidD_GetPreparsedData(handle, out nint descriptor))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read the Windows HID descriptor.");

        try
        {
            if (HidP_GetCaps(descriptor, out HidCaps caps) != 0x00110000)
                throw new InvalidOperationException("Could not read the HID report capabilities.");
            return new(attributes.Vendor, attributes.Product, attributes.Version, new string(name).TrimEnd('\0'),
                caps.UsagePage, caps.Usage, caps.InputLength, caps.OutputLength, caps.FeatureLength);
        }
        finally
        {
            HidD_FreePreparsedData(descriptor);
        }
    }

    internal static byte[] ReadFeature(SafeFileHandle handle, ushort length, byte reportId)
    {
        var report = new byte[length];
        report[0] = reportId;
        if (!HidD_GetFeature(handle, report, (uint)report.Length))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not read HID feature report {reportId:X2}.");
        return report;
    }

    internal static void WriteFeature(SafeFileHandle handle, byte[] report)
    {
        if (!HidD_SetFeature(handle, report, (uint)report.Length))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not send HID feature report {report[0]:X2}.");
    }

    private static void Check(int result)
    {
        if (result != 0)
            throw new InvalidOperationException($"Windows PnP error 0x{result:X} while reading HID interfaces.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidAttributes
    {
        internal int Size;
        internal ushort Vendor;
        internal ushort Product;
        internal ushort Version;
    }

    // HidP_GetCaps writes the complete 64-byte structure.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct HidCaps
    {
        internal ushort Usage;
        internal ushort UsagePage;
        internal ushort InputLength;
        internal ushort OutputLength;
        internal ushort FeatureLength;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out uint size, in Guid category, string? device, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CM_Get_Device_Interface_ListW(in Guid category, string? device, [Out] char[] paths, uint size, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint creation, uint flags, nint template);

    [DllImport("hid.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void HidD_GetHidGuid(out Guid category);

    [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetAttributes(SafeFileHandle handle, ref HidAttributes attributes);

    [DllImport("hid.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetProductString(SafeFileHandle handle, [Out] char[] product, uint length);

    [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint descriptor);

    [DllImport("hid.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(nint descriptor);

    [DllImport("hid.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int HidP_GetCaps(nint descriptor, out HidCaps caps);

    [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetFeature(SafeFileHandle handle, [In, Out] byte[] report, uint length);

    [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_SetFeature(SafeFileHandle handle, byte[] report, uint length);
}
