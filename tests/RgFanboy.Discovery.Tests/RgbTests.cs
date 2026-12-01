using RGfanboy.Discovery;

internal static class RgbTests
{
    internal static void Run()
    {
        Check(RgbCommandOptions.Parse(["rgb", "set", "jaf", "#1234AB"]) ==
            new RgbCommandOptions("JAF", 0xAB3412), "parse and normalise RGB input");
        Check(RgbCommandOptions.Parse(["rgb", "set", "JAF", "12345"]) is null, "reject short colours");
        Check(RgbCommandOptions.Parse(["rgb", "set", "JAF", "12 456"]) is null, "reject malformed colours");
        Check(RgbCommandOptions.Parse(["rgb", "set", "all", "FFFFFF"]) is null, "require a single header");
        Check(RgbCommandOptions.Parse(["rgb", "list"]) == new RgbCommandOptions(null, 0), "list options");

        byte[] before = new byte[761];
        Array.Fill(before, (byte)0xC7);
        before[0] = 0x50;
        before[289] = 1;

        foreach (var (name, offset) in new[] { ("JARGB 1", 1), ("JARGB 2", 17), ("JARGB 3", 33), ("JAF", 49) })
        {
            byte[] after = MsiLightingReport.WithColour(before, name, 0xAB3412);
            Check(after.AsSpan(offset, 4).SequenceEqual(new byte[] { 2, 0x12, 0x34, 0xAB }), $"{name} solid RGB record");
            Check(after.AsSpan(0, offset).SequenceEqual(before.AsSpan(0, offset)) &&
                after.AsSpan(offset + 16, 289 - (offset + 16)).SequenceEqual(before.AsSpan(offset + 16, 289 - (offset + 16))),
                $"{name} preserves every other record");
            Check(after[offset + 13] == 0xC4 && after[offset + 14] == 0x77 && after[offset + 15] == 0xC7,
                $"{name} uses one colour at full brightness and clears Select All");
            Check(after.AsSpan(289).IndexOfAnyExcept((byte)0) == -1, $"{name} clears the store flag and zero-pads the HID buffer");
            Check(MsiLightingReport.HasColour(after, name, 0xAB3412), $"{name} matches readback");
            Check(!MsiLightingReport.HasColour(after, name, 0xAB3411), $"{name} rejects incorrect readback");
        }

        var off = MsiLightingReport.WithColour(before, "JAF", 0);
        Check(off[49] == 0 && MsiLightingReport.HasColour(off, "JAF", 0), "black turns the selected zone off");
        Check(before[49] == 0xC7 && before[289] == 1, "encoding doesn't mutate original configuration");
        Reject<ArgumentException>(() => MsiLightingReport.WithColour(before, "unknown", 0));
        Reject<InvalidDataException>(() => MsiLightingReport.WithColour(before[..289], "JAF", 0));
        Reject<InvalidDataException>(() => MsiLightingReport.WithColour(new byte[761], "JAF", 0));

        Console.WriteLine("34 RGB integration checks passed.");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException("RGB check failed: " + description);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(T).Name} from RGB validation.");
    }
}
