namespace RgFanboy.Discovery;

internal sealed class MsiLightingReport
{
    internal const byte Id = 0x50;
    internal const int Length = 290;
    private const int ZoneLength = 16;
    private const byte Off = 0;
    private const byte Steady = 2;
    private const byte UserColourAtFullBrightness = 0x34;

    internal static IReadOnlyList<string> HeaderNames { get; } =
        Array.AsReadOnly(new[] { "JAF", "JARGB 1", "JARGB 2", "JARGB 3" });

    internal static void Validate(ReadOnlySpan<byte> report)
    {
        if (report.Length < Length || report[0] != Id)
            throw new InvalidDataException("The MSI lighting controller returned an unexpected configuration report.");
    }

    internal static byte[] WithColour(ReadOnlySpan<byte> current, string header, uint colour)
    {
        Validate(current);
        int start = ZoneOffset(header);
        var update = new byte[current.Length];
        current[..Length].CopyTo(update);
        Span<byte> zone = update.AsSpan(start, ZoneLength);
        zone[0] = colour == 0 ? Off : Steady;
        zone[1] = (byte)colour;
        zone[2] = (byte)(colour >> 8);
        zone[3] = (byte)(colour >> 16);
        zone[13] &= 0xFC; // One active colour.
        zone[14] = (byte)((zone[14] & 0x43) | UserColourAtFullBrightness); // Keep direction and speed, scope to this zone.
        update[Length - 1] = 0; // Volatile change. Never commit the configuration to controller storage.
        return update;
    }

    internal static bool HasColour(ReadOnlySpan<byte> report, string header, uint colour)
    {
        Validate(report);
        int start = ZoneOffset(header);
        return report[start] == (colour == 0 ? Off : Steady) &&
            (colour == 0 || (uint)(report[start + 1] | (report[start + 2] << 8) | (report[start + 3] << 16)) == colour);
    }

    private static int ZoneOffset(string header)
    {
        // MSI's MS-7E62 area order in report 0x50 is JARGB 1/2/3, then JAF.
        int index = header switch
        {
            "JARGB 1" => 0,
            "JARGB 2" => 1,
            "JARGB 3" => 2,
            "JAF" => 3,
            _ => throw new ArgumentException("Select one supported MSI lighting header.", nameof(header))
        };
        return 1 + index * ZoneLength;
    }
}
