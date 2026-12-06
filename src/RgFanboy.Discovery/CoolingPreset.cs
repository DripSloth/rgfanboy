namespace RGfanboy.Discovery;

internal sealed record CoolingPreset(string Name, FanCurve Cpu, FanCurve Gpu)
{
    internal static IReadOnlyList<CoolingPreset> All { get; } =
    [
        new("Quiet", Curve(25, 40, 65, 100), Curve(25, 40, 75, 100)),
        new("Standard", Curve(40, 60, 80, 100), Curve(40, 60, 85, 100)),
        new("Performance", Curve(60, 80, 95, 100), Curve(60, 80, 95, 100))
    ];

    private static FanCurve Curve(int low, int medium, int high, int full) =>
        FanCurve.Create([new(40, low), new(55, medium), new(70, high), new(80, full)]);

    internal int GpuDemand(double? edgeCelsius) =>
        edgeCelsius is > 0 and <= 125 ? Gpu.Evaluate(edgeCelsius.Value) : 0;
}
