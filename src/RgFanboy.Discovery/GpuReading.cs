using System.Globalization;

namespace RGfanboy.Discovery;

internal sealed record GpuReading(string Name, double? EdgeCelsius, double? HotspotCelsius, int? FanRpm,
    double? UsagePercent = null)
{
    internal bool HasValue => EdgeCelsius.HasValue || HotspotCelsius.HasValue || FanRpm.HasValue || UsagePercent.HasValue;

    public override string ToString()
    {
        string edge = Temperature(EdgeCelsius);
        string hotspot = Temperature(HotspotCelsius);
        string fan = FanRpm is int rpm ? $"{rpm} RPM" : "unavailable";
        string usage = UsagePercent is double percent ? $", load {percent:0.#}%" : "";
        return $"{Name}: edge {edge}, hotspot {hotspot}, fan {fan}{usage}";
    }

    private static string Temperature(double? value) => value is double celsius
        ? $"{celsius.ToString("0.#", CultureInfo.InvariantCulture)} °C"
        : "unavailable";
}
