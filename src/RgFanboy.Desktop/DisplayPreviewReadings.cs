using RGfanboy.Discovery;

namespace RGfanboy_Desktop;

internal readonly record struct DisplayPreviewReadings(int? Temperature, int? Rpm, int? Load, int? Clock, int Ring, int Bar)
{
    internal static DisplayPreviewReadings FromLayout(DisplayLayout layout, double? cpuTemperature, int? cpuLoad,
        int? clock, GpuReading? gpu, FanHeaderReading[] fans)
    {
        int? celsius = DisplayFrame.TryRoundReading(layout.ReadTemperature(cpuTemperature, gpu), 125);
        int? load = DisplayFrame.TryRoundReading(cpuLoad, 100);
        int ring = layout.Ring switch
        {
            DisplayRing.CpuUsage => ((load ?? 0) + 2) / 5,
            DisplayRing.GpuUsage => ((DisplayFrame.TryRoundReading(gpu?.UsagePercent, 100) ?? 0) + 2) / 5,
            DisplayRing.Temperature => Math.Min(20, ((celsius ?? 0) + 2) / 5),
            _ => 0
        };
        return new(celsius is int measured ? DisplayFrame.InDisplayUnits(measured, layout.Fahrenheit) : null,
            DisplayFrame.TryRoundReading(layout.ReadRpm(gpu, fans), 9999), load, clock, ring,
            layout.TemperatureBar && celsius is int t ? DisplayFrame.TemperatureSegments(t) : 0);
    }
}
