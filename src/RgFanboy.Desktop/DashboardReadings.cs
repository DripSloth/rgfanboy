using RGfanboy.Discovery;

namespace RGfanboy_Desktop;

internal static class DashboardReadings
{
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(6);

    internal static bool IsReading(double? value) => value is double number && double.IsFinite(number);

    internal static string Format(double? value, string unit, TimeSpan age) =>
        value is not double number || !double.IsFinite(number) ? "Unavailable" :
        age >= StaleAfter ? "Stale" :
        unit switch { "" => $"{number:0.#}", "%" => $"{number:0.#}%", _ => $"{number:0.#} {unit}" };
}

internal static class CurvePointEdit
{
    internal static FanCurve.Point? Drag(FanCurve curve, int index, double temperature, int duty)
    {
        var points = curve.Points;
        var previous = index > 0 ? points[index - 1] : null;
        var next = index + 1 < points.Count ? points[index + 1] : null;
        double minimum = previous is null ? 0 : double.BitIncrement(previous.TemperatureC);
        double maximum = next is null ? 100 : double.BitDecrement(next.TemperatureC);
        double roundedMinimum = Math.Ceiling(minimum * 100) / 100;
        double roundedMaximum = Math.Floor(maximum * 100) / 100;
        if (roundedMinimum >= minimum && roundedMaximum <= maximum && roundedMinimum <= roundedMaximum)
            (minimum, maximum) = (roundedMinimum, roundedMaximum);
        return double.IsFinite(temperature) && minimum <= maximum
            ? new(Math.Clamp(Math.Round(temperature, 2), minimum, maximum),
                Math.Clamp(duty, previous?.DutyPercent ?? 0, next?.DutyPercent ?? 100))
            : null;
    }
}
