using System.Globalization;

namespace RgFanboy.Discovery;

internal sealed record GpuReading(string Name, double? EdgeCelsius, double? HotspotCelsius, int? FanRpm)
{
    internal bool HasValue => EdgeCelsius.HasValue || HotspotCelsius.HasValue || FanRpm.HasValue;

    public override string ToString()
    {
        string edge = Temperature(EdgeCelsius);
        string hotspot = Temperature(HotspotCelsius);
        string fan = FanRpm is int rpm ? $"{rpm} RPM" : "unavailable";
        return $"{Name}: edge {edge}, hotspot {hotspot}, fan {fan}";
    }

    private static string Temperature(double? value) => value is double celsius
        ? $"{celsius.ToString("0.#", CultureInfo.InvariantCulture)} °C"
        : "unavailable";
}
