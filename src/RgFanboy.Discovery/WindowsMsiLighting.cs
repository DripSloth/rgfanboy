using Microsoft.Win32;
using System.Runtime.Versioning;

namespace RgFanboy.Discovery;

[SupportedOSPlatform("windows")]
internal static class WindowsMsiLighting
{
    private const string BoardName = "MAG B850 TOMAHAWK MAX WIFI (MS-7E62)";
    private const string ProductName = "MYSTIC LIGHT";

    internal static HidCollection Inspect()
    {
        var (path, info) = Find();
        using var handle = WindowsHid.Open(path, WindowsHid.ReadAccess, WindowsHid.Shared, 0, ProductName);
        var report = WindowsHid.ReadFeature(handle, info.FeatureLength, MsiLightingReport.Id);
        MsiLightingReport.Validate(report);
        RequireVerifiedRevision(info);
        return info;
    }

    internal static void SetColour(string header, uint colour)
    {
        var (path, info) = Find();
        RequireVerifiedRevision(info);
        using var handle = WindowsHid.Open(path, WindowsHid.ReadAccess | WindowsHid.WriteAccess, 0, 0, ProductName);
        if (WindowsHid.Describe(handle) != info)
            throw new InvalidOperationException("The MSI lighting device changed before the write handle was opened.");

        var original = WindowsHid.ReadFeature(handle, info.FeatureLength, MsiLightingReport.Id);
        WindowsHid.WriteFeature(handle, MsiLightingReport.WithColour(original, header, colour));
        var readback = WindowsHid.ReadFeature(handle, info.FeatureLength, MsiLightingReport.Id);
        if (!MsiLightingReport.HasColour(readback, header, colour))
            throw new IOException("The MSI controller report did not confirm the requested colour. Check the lighting before retrying.");
    }

    private static (string Path, HidCollection Info) Find()
    {
        const string bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
        if (Registry.GetValue(bios, "BaseBoardProduct", null) is not string board ||
            !board.Equals(BoardName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Direct lighting supports the {BoardName}.");

        var device = WindowsHid.Find(0x0DB0, 0x0076, ProductName, 0xFF00, 1);
        if (device.Info.FeatureLength < MsiLightingReport.Length)
            throw new InvalidOperationException("The MSI lighting HID descriptor does not expose the expected feature report.");
        return device;
    }

    private static void RequireVerifiedRevision(HidCollection info)
    {
        if (info.Version != 0x0001 || info.FeatureLength != 761)
            throw new InvalidOperationException($"Lighting writes are unverified for HID revision {info.Version:X4} ({info.FeatureLength}-byte feature buffer).");
    }
}
