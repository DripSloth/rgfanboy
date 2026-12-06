using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.Versioning;

namespace RGfanboy.Discovery;

[SupportedOSPlatform("windows")]
internal static class WindowsMsiLighting
{
    private const string BoardName = "MAG B850 TOMAHAWK MAX WIFI (MS-7E62)";
    private const string ProductName = "MYSTIC LIGHT";

    internal static HidCollection Inspect() => Inspect(out _);

    internal static HidCollection Inspect(out byte[] report)
    {
        var (path, info) = Find();
        using var handle = WindowsHid.Open(path, WindowsHid.ReadAccess, WindowsHid.Shared, 0, ProductName);
        report = WindowsHid.ReadFeature(handle, info.FeatureLength, MsiLightingReport.Id);
        MsiLightingReport.Validate(report);
        RequireVerifiedRevision(info);
        return info;
    }

    internal static void SetColour(string header, uint colour)
    {
        using var session = OpenWriter();
        session.Write([new(header, colour)]);
    }

    internal static Writer OpenWriter()
    {
        var (path, info) = Find();
        RequireVerifiedRevision(info);
        var handle = WindowsHid.Open(path, WindowsHid.ReadAccess | WindowsHid.WriteAccess, 0, 0, ProductName);
        try
        {
            if (WindowsHid.Describe(handle) != info)
                throw new InvalidOperationException("The MSI lighting device changed before the write handle was opened.");
            return new Writer(handle, info.FeatureLength);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal sealed class Writer(SafeFileHandle handle, ushort length) : IDisposable
    {
        private readonly MsiLightingWriteSession session = new(
            () => WindowsHid.ReadFeature(handle, length, MsiLightingReport.Id),
            report => WindowsHid.WriteFeature(handle, report), Thread.Sleep);

        internal void Write(IReadOnlyList<MsiLightingOutput> outputs) => session.TryWrite(outputs);

        internal bool TryWriteFrame(IReadOnlyList<MsiLightingOutput> outputs) =>
            session.TryWrite(outputs, playback: true);

        public void Dispose() => handle.Dispose();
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
