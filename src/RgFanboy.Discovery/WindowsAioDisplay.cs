using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RgFanboy.Discovery;

internal sealed record AioDisplayInfo(ushort Version, ushort UsagePage, ushort Usage, ushort InputLength,
    ushort OutputLength, ushort FeatureLength)
{
    internal const string ProductName = "MLQ-Core-Nex-Digital-WH";
    internal bool SupportsWrites =>
        Version == 0x1003 && UsagePage == 0x00FF && Usage == 1 && OutputLength == DisplayFrame.ReportLength;
}

internal sealed class WindowsAioDisplay : IDisposable
{
    private const int Success = 0;
    private const int BufferSmall = 0x1A;
    private const string HidId = "#VID_2516&PID_0234";
    private readonly FileStream stream;

    private WindowsAioDisplay(FileStream stream) => this.stream = stream;

    internal static AioDisplayInfo Inspect() => Find().Info;

    internal static WindowsAioDisplay Open()
    {
        var (path, info) = Find();
        if (!info.SupportsWrites)
            throw new InvalidOperationException("The Cooler Master display firmware or HID output report does not match the verified device.");

        const uint GenericWrite = 0x40000000;
        const uint Overlapped = 0x40000000;
        SafeFileHandle write = OpenHandle(path, GenericWrite, 0, Overlapped);
        try
        {
            if (ReadInfo(write) != info)
                throw new InvalidOperationException("The Cooler Master display changed before the write handle was opened.");
            return new WindowsAioDisplay(new FileStream(write, FileAccess.Write, bufferSize: 0, isAsync: true));
        }
        catch
        {
            write.Dispose();
            throw;
        }
    }

    internal void Write(DisplayFrame frame, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            stream.WriteAsync(frame.Encode(), timeout.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new IOException("Timed out writing the Cooler Master display report.");
        }
    }

    public void Dispose() => stream.Dispose();

    private static (string Path, AioDisplayInfo Info) Find()
    {
        HidD_GetHidGuid(out Guid category);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Check(CM_Get_Device_Interface_List_SizeW(out uint size, in category, null, 0));
            var paths = new char[size];
            int result = CM_Get_Device_Interface_ListW(in category, null, paths, size, 0);
            if (result == BufferSmall)
                continue;
            Check(result);

            var matches = new List<(string Path, AioDisplayInfo Info)>();
            foreach (string path in new string(paths).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!path.Contains(HidId + "#", StringComparison.OrdinalIgnoreCase) &&
                    !path.Contains(HidId + "&", StringComparison.OrdinalIgnoreCase))
                    continue;
                using var handle = OpenHandle(path, 0, 3, 0);
                if (ReadInfo(handle) is { UsagePage: 0x00FF, Usage: 1 } info)
                    matches.Add((path, info));
            }

            return matches.Count switch
            {
                1 => matches[0],
                0 => throw new InvalidOperationException("The Cooler Master Core Nex Digital display (2516:0234) was not found."),
                _ => throw new InvalidOperationException("Multiple matching Cooler Master displays were found.")
            };
        }

        throw new InvalidOperationException("The HID device list kept changing. Try again.");
    }

    private static AioDisplayInfo? ReadInfo(SafeFileHandle handle)
    {
        var attributes = new HidAttributes { Size = Marshal.SizeOf<HidAttributes>() };
        var product = new char[128];
        if (!HidD_GetAttributes(handle, ref attributes) ||
            !HidD_GetProductString(handle, product, (uint)(product.Length * sizeof(char))) ||
            !HidD_GetPreparsedData(handle, out nint descriptor))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read the Cooler Master HID descriptor.");
        }

        try
        {
            if (attributes.Vendor != 0x2516 || attributes.Product != 0x0234 ||
                new string(product).TrimEnd('\0') != AioDisplayInfo.ProductName)
                return null;
            if (HidP_GetCaps(descriptor, out HidCaps caps) != 0x00110000)
                throw new InvalidOperationException("Could not read the Cooler Master HID report capabilities.");
            return new AioDisplayInfo(attributes.Version, caps.UsagePage, caps.Usage,
                caps.InputLength, caps.OutputLength, caps.FeatureLength);
        }
        finally
        {
            HidD_FreePreparsedData(descriptor);
        }
    }

    private static SafeFileHandle OpenHandle(string path, uint access, uint share, uint flags)
    {
        var handle = CreateFileW(path, access, share, 0, 3, flags, 0);
        if (!handle.IsInvalid)
            return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(error, $"Could not open the Cooler Master HID collection (Win32 {error}). Close MasterCTRL and any other display client.");
    }

    private static void Check(int result)
    {
        if (result != Success)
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

    // Only the first five fields are used. Windows writes the entire 64-byte structure.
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
}
