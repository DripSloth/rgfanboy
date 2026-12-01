using System.Net.Sockets;

namespace RgFanboy.Discovery;

internal sealed record RgbCommandOptions(string? Zone, uint Colour)
{
    internal static RgbCommandOptions? Parse(string[] args)
    {
        if (args is ["rgb", "list"])
            return new RgbCommandOptions(null, 0);
        if (args is not ["rgb", "set", var header, var value])
            return null;

        string? zone = Array.Find(OpenRgbDevice.HeaderNames, name => name.Equals(header, StringComparison.OrdinalIgnoreCase));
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

internal static class RgbCommands
{
    internal static int Run(RgbCommandOptions options)
    {
        try
        {
            using var sdk = OpenRgbClient.Connect();
            var board = sdk.FindMotherboard();
            if (options.Zone is null)
            {
                Console.WriteLine($"{OpenRgbDevice.Name} (0DB0:0076, OpenRGB SDK)");
                Console.WriteLine(board.DirectMode ? "Mode: Direct" : "Mode: unavailable for colour control");
                foreach (var header in OpenRgbDevice.HeaderNames)
                {
                    var zones = board.Zones.Where(zone => zone.Name == header).ToArray();
                    if (zones.Length == 1)
                        Console.WriteLine($"{header}: {zones[0].Colours.Length} configured LEDs (max {zones[0].Maximum})");
                    else
                        Console.WriteLine($"{header}: unavailable");
                }
                return 0;
            }

            var zone = board.GetWritableZone(options.Zone);
            sdk.SetColour(board, zone, options.Colour);
            Console.WriteLine($"OpenRGB confirmed {options.ColourText} in its colour state for {zone.Name} ({zone.Colours.Length} LEDs).");
            return 0;
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException)
        {
            Console.Error.WriteLine("The local OpenRGB SDK server is unavailable. Start it on 127.0.0.1:6742.");
            return 1;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
