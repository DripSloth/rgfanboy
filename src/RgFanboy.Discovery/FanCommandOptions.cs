using System.Globalization;

namespace RgFanboy.Discovery;

internal sealed record FanCommandOptions(
    int? Duty, int Seconds, string? CurvePath = null, int? CurveCount = null, bool CheckCurve = false)
{
    internal static FanCommandOptions? Parse(string[] arguments)
    {
        if (arguments is ["fans", "list"])
            return new FanCommandOptions(null, 0);

        if (arguments is ["fans", "curve", "check", var checkPath])
            return new FanCommandOptions(null, 0, checkPath, CheckCurve: true);

        if (arguments is ["fans", "curve", "ez-conn", var curvePath])
            return new FanCommandOptions(null, 0, curvePath);

        if (arguments is ["fans", "curve", "ez-conn", var boundedPath, "--count", var countArg] &&
            int.TryParse(countArg, NumberStyles.None, CultureInfo.InvariantCulture, out int count) && count > 0)
        {
            return new FanCommandOptions(null, 0, boundedPath, count);
        }

        if (arguments is ["fans", "set", "ez-conn", var dutyArg, "--seconds", var secondsArg] &&
            int.TryParse(dutyArg, NumberStyles.None, CultureInfo.InvariantCulture, out int duty) &&
            int.TryParse(secondsArg, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) &&
            duty is >= 1 and <= 100 && seconds is >= 3 and <= 30)
        {
            return new FanCommandOptions(duty, seconds);
        }

        return null;
    }
}
