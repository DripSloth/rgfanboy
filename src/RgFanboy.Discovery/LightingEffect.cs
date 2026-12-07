namespace RGfanboy.Discovery;

internal enum LightingPattern { Solid, Breathing, Crossfade, Alternate, Rainbow, BoardBreathing, BoardColourRing }
internal enum LightingSpeed { Slow, Medium, Fast }

internal sealed record LightingEffect(LightingPattern Pattern, uint Primary, uint Secondary, int PeriodSeconds,
    LightingSpeed BoardSpeed = LightingSpeed.Medium)
{
    public int BrightnessPercent { get; init; } = 100;
    public int OpacityPercent { get; init; } = 100;
    internal bool RunsOnBoard => IsBoardPattern(Pattern);
    internal bool RequiresFrames => Pattern != LightingPattern.Solid && !RunsOnBoard;

    internal static bool IsBoardPattern(LightingPattern pattern) =>
        pattern is LightingPattern.BoardBreathing or LightingPattern.BoardColourRing;

    internal uint ColourAt(double seconds)
    {
        if (!RequiresFrames)
            return OutputColour(Primary);

        double phase = seconds % PeriodSeconds / PeriodSeconds;
        double wave = (1 - Math.Cos(phase * 2 * Math.PI)) / 2;
        uint colour = Pattern switch
        {
            LightingPattern.Breathing => Blend(0, Primary, 1 - 0.92 * wave),
            LightingPattern.Crossfade => Blend(Primary, Secondary, wave),
            LightingPattern.Alternate => phase < 0.5 ? Primary : Secondary,
            LightingPattern.Rainbow => Rainbow(phase),
            _ => throw new ArgumentOutOfRangeException(nameof(Pattern))
        };
        return OutputColour(colour);
    }

    // LEDs have RGB channels only. Opacity blends the colour towards black.
    internal uint OutputColour(uint colour) =>
        Blend(0, colour, BrightnessPercent * (double)OpacityPercent / 10000);

    private static readonly uint[] RainbowStops = [0x0000FF, 0x00FFFF, 0x00FF00, 0xFFFF00, 0xFF0000, 0xFF00FF, 0x0000FF];

    private static uint Rainbow(double phase)
    {
        double position = phase * (RainbowStops.Length - 1);
        int stop = (int)position;
        return Blend(RainbowStops[stop], RainbowStops[stop + 1], position - stop);
    }

    private static uint Blend(uint from, uint to, double amount)
    {
        uint result = 0;
        for (int shift = 0; shift < 24; shift += 8)
        {
            double start = (from >> shift) & 0xFF;
            double end = (to >> shift) & 0xFF;
            result |= (uint)Math.Round(start + (end - start) * amount) << shift;
        }
        return result;
    }
}
