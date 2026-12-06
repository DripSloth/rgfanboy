namespace RGfanboy.Discovery;

internal readonly record struct FanSample(float? Duty, float? Rpm)
{
    internal bool IsRunning => Duty is >= 0 and <= 100 && Rpm is float rpm && float.IsFinite(rpm) && rpm > 0;

    internal bool MatchesDuty(float requested, int tolerance) =>
        Duty is float duty && Math.Abs(duty - requested) <= tolerance;

    public override string ToString()
    {
        string duty = Duty is float value ? FormattableString.Invariant($"{value:0.#}%") : "unavailable";
        string rpm = Rpm is float speed ? FormattableString.Invariant($"{speed:0} RPM") : "unavailable";
        return $"{duty} duty, {rpm}";
    }
}

internal sealed record FanHoldResult(FanSample Before, FanSample During, FanSample After);

internal enum FanOutputPhase { Curve, Boost, Restoring, Restored }

internal readonly record struct FanOutputUpdate(FanOutputPhase Phase, FanSample? Fan = null,
    int? Demand = null, float? Celsius = null, int? Override = null, bool Emergency = false);

internal interface IManualFanChannel
{
    FanSample Read();
    void SetDuty(int percent);
    void Restore();
}

internal static class ManualFanHold
{
    internal const int MinimumIncrease = 10;
    internal const int ManualDutyTolerance = 2;
    private const int RestoredDutyTolerance = 7;
    private const int RestorePollCount = 30;

    internal static FanHoldResult Run(
        IManualFanChannel channel,
        int requestedDuty,
        TimeSpan duration,
        Action<TimeSpan> waitForHold,
        Action<TimeSpan> waitForRestore,
        Action<FanOutputUpdate>? output = null)
    {
        if (requestedDuty is < 1 or > 100 || duration < TimeSpan.FromSeconds(3) || duration > TimeSpan.FromSeconds(30))
            throw new ArgumentOutOfRangeException(nameof(requestedDuty), "Use a duty from 1–100% and a hold from 3–30 seconds.");

        FanSample before = channel.Read();
        if (!before.IsRunning)
            throw new InvalidOperationException("A running EZ-Connect fan and a readable baseline duty are required.");

        float baseline = before.Duty!.Value;
        if (requestedDuty < baseline + MinimumIncrease)
            throw new InvalidOperationException($"Set the duty at least {MinimumIncrease} percentage points above the current {baseline:0.#}%.");

        FanSample during;
        FanSample after;
        try
        {
            channel.SetDuty(requestedDuty);
            output?.Invoke(new(FanOutputPhase.Boost, Demand: requestedDuty, Override: requestedDuty));
            waitForHold(duration);
            during = channel.Read();
            if (!during.IsRunning || !during.MatchesDuty(requestedDuty, ManualDutyTolerance))
            {
                throw new InvalidOperationException(
                    $"Could not verify the requested {requestedDuty}% duty. Baseline was {before}. During the hold it reported {during}.");
            }
        }
        finally
        {
            after = Restore(channel, before, waitForRestore, output);
        }

        return new FanHoldResult(before, during, after);
    }

    internal static FanSample Restore(IManualFanChannel channel, FanSample before, Action<TimeSpan> wait,
        Action<FanOutputUpdate>? output)
    {
        output?.Invoke(new(FanOutputPhase.Restoring));
        channel.Restore();
        var after = VerifyRestoration(channel, before, wait);
        output?.Invoke(new(FanOutputPhase.Restored, after));
        return after;
    }

    internal static FanSample VerifyRestoration(IManualFanChannel channel, FanSample before, Action<TimeSpan> wait)
    {
        FanSample after = default;
        // BIOS Smart Fan can ramp the duty down over several seconds after restoration.
        for (int poll = 0; poll < RestorePollCount; poll++)
        {
            wait(TimeSpan.FromSeconds(2));
            after = channel.Read();
            if (after.IsRunning && after.MatchesDuty(before.Duty!.Value, RestoredDutyTolerance))
                return after;
        }

        throw new InvalidOperationException($"Could not verify restoration. Baseline was {before}. After restore it reported {after}.");
    }
}
