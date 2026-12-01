using System.ComponentModel;
using System.Runtime.Versioning;

namespace RGfanboy.Discovery;

internal sealed record RgbCommandOptions(string? Zone, uint Colour)
{
    internal static RgbCommandOptions? Parse(string[] args)
    {
        if (args is ["rgb", "list"])
            return new RgbCommandOptions(null, 0);
        if (args is not ["rgb", "set", var header, var value])
            return null;

        string? zone = MsiLightingReport.HeaderNames.FirstOrDefault(name => name.Equals(header, StringComparison.OrdinalIgnoreCase));
        ReadOnlySpan<char> hex = value.StartsWith('#') ? value.AsSpan(1) : value;
        Span<byte> channels = stackalloc byte[3];
        if (zone is null || hex.Length != 6 ||
            Convert.FromHexString(hex, channels, out _, out _) != System.Buffers.OperationStatus.Done)
        {
            return null;
        }

        uint colour = (uint)(channels[0] | (channels[1] << 8) | (channels[2] << 16));
        return new RgbCommandOptions(zone, colour);
    }

    internal string ColourText => $"#{Colour & 0xff:X2}{(Colour >> 8) & 0xff:X2}{(Colour >> 16) & 0xff:X2}";
}

[SupportedOSPlatform("windows")]
internal static class RgbCommands
{
    internal static int Run(RgbCommandOptions options)
    {
        try
        {
            if (options.Zone is null)
            {
                var info = WindowsMsiLighting.Inspect();
                Console.WriteLine($"MSI Mystic Light (0DB0:0076, HID revision {info.Version:X4}, {info.FeatureLength}-byte feature buffer)");
                foreach (var header in MsiLightingReport.HeaderNames)
                    Console.WriteLine(header);
                return 0;
            }

            WindowsMsiLighting.SetColour(options.Zone, options.Colour);
            Console.WriteLine($"{options.Zone} · sent {options.ColourText} over HID · controller report matched.");
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
