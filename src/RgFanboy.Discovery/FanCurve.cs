using System.Text.Json;
using System.Text.Json.Serialization;

namespace RGfanboy.Discovery;

internal sealed class FanCurve
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly Point[] points;

    private FanCurve(Point[] points) => this.points = points;

    internal int PointCount => points.Length;
    internal IReadOnlyList<Point> Points => Array.AsReadOnly(points);
    internal string ToJson() => JsonSerializer.Serialize(points, new JsonSerializerOptions { WriteIndented = true });

    internal static FanCurve Load(string path) => Parse(File.ReadAllText(path));

    internal static FanCurve Parse(string json)
    {
        Point[]? points;
        try
        {
            points = JsonSerializer.Deserialize<Point[]>(json, JsonOptions);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Invalid fan curve JSON: {error.Message}", error);
        }

        return Create(points ?? []);
    }

    internal static FanCurve Create(IEnumerable<Point> values)
    {
        var points = values.ToArray();
        if (points is not { Length: >= 2 and <= 16 })
            throw new InvalidDataException("A fan curve must contain 2–16 points.");

        for (int i = 0; i < points.Length; i++)
        {
            var point = points[i];
            if (point is null || !double.IsFinite(point.TemperatureC) ||
                point.TemperatureC is < 0 or > 100 || point.DutyPercent is < 0 or > 100)
                throw new InvalidDataException("Each point requires a temperature from 0–100 °C and an integer duty from 0–100%.");

            if (i > 0 && (point.TemperatureC <= points[i - 1].TemperatureC || point.DutyPercent < points[i - 1].DutyPercent))
                throw new InvalidDataException("Curve temperatures must increase strictly and duty must never fall as temperature rises.");
        }

        return new FanCurve(points);
    }

    internal int Evaluate(double celsius)
    {
        if (celsius <= points[0].TemperatureC)
            return points[0].DutyPercent;

        for (int i = 1; i < points.Length; i++)
        {
            var upper = points[i];
            if (celsius <= upper.TemperatureC)
            {
                var lower = points[i - 1];
                double position = (celsius - lower.TemperatureC) / (upper.TemperatureC - lower.TemperatureC);
                return (int)Math.Ceiling(lower.DutyPercent + position * (upper.DutyPercent - lower.DutyPercent));
            }
        }

        return points[^1].DutyPercent;
    }

    internal sealed record Point(
        [property: JsonPropertyName("temperatureC")] double TemperatureC,
        [property: JsonPropertyName("dutyPercent")] int DutyPercent);
}
