namespace RGfanboy.Discovery;

internal readonly record struct CurveObservation(float Celsius, int Demand, int? Override, FanSample Fan, bool Emergency);

internal static class FanCurveSession
{
    internal const int EmergencyCelsius = 80;
    private const int EmergencyClearCelsius = 75;
    private const int IncreaseStep = 3;
    private const int CooldownStep = 5;
    private const int CooldownSamples = 3;
    private const int ApplyReadbackAttempts = 4;

    internal static FanSample? Run(
        FanCurve curve,
        IManualFanChannel channel,
        Func<float?> readTemperature,
        int? sampleCount,
        Action<TimeSpan> wait,
        Action<TimeSpan> waitForRestore,
        Action<CurveObservation> report,
        Func<int>? secondaryDemand = null,
        Action<FanOutputUpdate>? output = null)
    {
        int? activeDuty = null;
        FanSample firmware = default;
        FanSample? restored = null;
        bool emergency = false;
        int coolSamples = 0;

        try
        {
            for (int sample = 0; sampleCount is not int limit || sample < limit; sample++)
            {
                float? temperature = readTemperature();
                if (temperature is not (> 0 and <= 125))
                    throw new InvalidOperationException("A fresh and plausible CPU temperature is unavailable. Ending curve control.");

                float celsius = temperature.Value;
                FanSample measured = ReadRunningFan();
                emergency = celsius >= EmergencyCelsius || (emergency && celsius > EmergencyClearCelsius);
                int demand = emergency ? 100 : Math.Max(curve.Evaluate(celsius), Math.Clamp(secondaryDemand?.Invoke() ?? 0, 0, 100));

                if (activeDuty is int held)
                {
                    if (!measured.MatchesDuty(held, ManualFanHold.ManualDutyTolerance))
                        throw new InvalidOperationException($"EZ-Connect duty no longer matches the {held}% override. It reported {measured}.");

                    if (demand > held && (emergency || demand - held >= IncreaseStep))
                    {
                        measured = Apply(demand);
                        coolSamples = 0;
                    }
                    else
                    {
                        coolSamples = !emergency && held - demand >= CooldownStep ? coolSamples + 1 : 0;
                        if (coolSamples >= CooldownSamples)
                        {
                            measured = Release();
                            coolSamples = 0;
                        }
                    }
                }
                else if (demand >= measured.Duty!.Value + (emergency ? 1 : ManualFanHold.MinimumIncrease))
                {
                    firmware = measured;
                    measured = Apply(demand);
                }

                report(new CurveObservation(celsius, demand, activeDuty, measured, emergency));
                output?.Invoke(new(FanOutputPhase.Curve, measured, demand, celsius, activeDuty, emergency));
                if (sampleCount is null || sample + 1 < sampleCount.Value)
                    wait(TimeSpan.FromSeconds(2));
            }
        }
        finally
        {
            if (activeDuty.HasValue)
                Release();
        }

        return restored;

        FanSample ReadRunningFan()
        {
            FanSample sample = channel.Read();
            if (!sample.IsRunning)
                throw new InvalidOperationException($"EZ-Connect duty or tachometer feedback is unavailable. It reported {sample}.");

            return sample;
        }

        FanSample Apply(int duty)
        {
            activeDuty = duty;
            channel.SetDuty(duty);
            FanSample observed = default;
            for (int attempt = 0; attempt < ApplyReadbackAttempts; attempt++)
            {
                wait(TimeSpan.FromSeconds(1));
                observed = ReadRunningFan();
                if (observed.MatchesDuty(duty, ManualFanHold.ManualDutyTolerance))
                    return observed;
            }

            throw new InvalidOperationException($"Could not verify the requested {duty}% curve duty. EZ-Connect reported {observed}.");
        }

        FanSample Release()
        {
            activeDuty = null;
            FanSample result = ManualFanHold.Restore(channel, firmware, waitForRestore, output);
            restored = result;
            return result;
        }
    }
}
