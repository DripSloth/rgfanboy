namespace RGfanboy.Discovery;

internal readonly record struct MsiLightingOutput(string Header, uint Colour,
    LightingPattern Pattern = LightingPattern.Solid, LightingSpeed Speed = LightingSpeed.Medium);

internal sealed class MsiLightingReport
{
    internal const byte Id = 0x50;
    internal const int Length = 290;
    private const int ZoneLength = 16;
    private const byte Off = 0;
    private const byte Steady = 2;
    private const byte Breathing = 4;
    private const byte ColourRing = 5;
    private const byte FullBrightness = 0x14;
    private const byte UserColourAtFullBrightness = 0x20 | FullBrightness;

    internal static IReadOnlyList<string> HeaderNames { get; } =
        Array.AsReadOnly(new[] { "JAF", "JARGB 1", "JARGB 2", "JARGB 3" });

    internal static void Validate(ReadOnlySpan<byte> report)
    {
        if (report.Length < Length || report[0] != Id)
            throw new InvalidDataException("The MSI lighting controller returned an unexpected configuration report.");
    }

    internal static byte[] WithOutputs(ReadOnlySpan<byte> current, IReadOnlyList<MsiLightingOutput> outputs)
    {
        Validate(current);
        var update = new byte[current.Length];
        current[..Length].CopyTo(update);
        foreach (var output in outputs)
        {
            Span<byte> zone = update.AsSpan(ZoneOffset(output.Header), ZoneLength);
            zone[0] = Mode(output);
            if (output.Pattern != LightingPattern.BoardColourRing)
            {
                zone[1] = (byte)output.Colour;
                zone[2] = (byte)(output.Colour >> 8);
                zone[3] = (byte)(output.Colour >> 16);
            }
            zone[13] = (byte)((zone[13] & 0xFC) | ColourCountBits(output));
            // Keep direction and the existing cycle byte. Clear the per-record select-all bit.
            zone[14] = output.Pattern == LightingPattern.Solid
                ? (byte)((zone[14] & 0x43) | UserColourAtFullBrightness)
                : (byte)((zone[14] & 0x40) | BoardOptions(output));
        }
        update[Length - 1] = 0; // Volatile change. Never commit the configuration to controller storage.
        return update;
    }

    internal static bool HasOutput(ReadOnlySpan<byte> report, MsiLightingOutput output)
    {
        Validate(report);
        var zone = report.Slice(ZoneOffset(output.Header), ZoneLength);
        if (zone[0] != Mode(output))
            return false;
        if (LightingEffect.IsBoardPattern(output.Pattern) &&
            ((zone[13] & 3) != ColourCountBits(output) || (zone[14] & 0xBF) != BoardOptions(output)))
            return false;
        return zone[0] is Off or ColourRing ||
            (uint)(zone[1] | (zone[2] << 8) | (zone[3] << 16)) == output.Colour;
    }

    internal static MsiLightingOutput? ReadOutput(ReadOnlySpan<byte> report, string header)
    {
        Validate(report);
        var zone = report.Slice(ZoneOffset(header), ZoneLength);
        uint colour = (uint)(zone[1] | (zone[2] << 8) | (zone[3] << 16));
        return zone[0] switch
        {
            Off => new(header, 0),
            Steady => new(header, colour),
            Breathing => new(header, colour, LightingPattern.BoardBreathing, (LightingSpeed)(zone[14] & 3)),
            ColourRing => new(header, 0, LightingPattern.BoardColourRing, (LightingSpeed)(zone[14] & 3)),
            _ => null
        };
    }

    private static byte Mode(MsiLightingOutput output) => output.Pattern switch
    {
        LightingPattern.Solid => output.Colour == 0 ? Off : Steady,
        LightingPattern.BoardBreathing => Breathing,
        LightingPattern.BoardColourRing => ColourRing,
        _ => throw new ArgumentException("Software effects must send an individual solid frame.", nameof(output))
    };

    // Breathing uses one supplied colour. Colour Ring uses the controller's generated palette.
    private static byte ColourCountBits(MsiLightingOutput output) =>
        output.Pattern == LightingPattern.BoardColourRing ? (byte)3 : (byte)0;

    private static byte BoardOptions(MsiLightingOutput output)
    {
        if (!Enum.IsDefined(output.Speed))
            throw new ArgumentException("Choose a supported motherboard effect speed.", nameof(output));
        return (byte)((output.Pattern == LightingPattern.BoardColourRing ? FullBrightness : UserColourAtFullBrightness) |
            (byte)output.Speed);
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
