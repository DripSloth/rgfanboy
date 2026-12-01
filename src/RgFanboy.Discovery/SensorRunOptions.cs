using System.Globalization;

namespace RgFanboy.Discovery;

internal sealed record SensorRunOptions(bool Watch, int? SampleCount, bool IncludeBoard = false)
{
    internal static SensorRunOptions Snapshot { get; } = new(false, 1);

    internal static SensorRunOptions? Parse(string[] arguments)
    {
        if (arguments is not ["sensors", ..])
            return null;

        ReadOnlySpan<string> options = arguments.AsSpan(1);
        bool includeBoard = options is ["--hwinfo", ..];
        if (includeBoard)
            options = options[1..];

        return options switch
        {
            [] => includeBoard ? new SensorRunOptions(false, 1, true) : Snapshot,
            ["--watch"] => new SensorRunOptions(true, null, includeBoard),
            ["--watch", "--count", var countText]
                when int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out int count) && count > 0
                => new SensorRunOptions(true, count, includeBoard),
            _ => null
        };
    }
}
