using RGfanboy.Discovery;

internal static class CurveTests
{
    internal static void Run()
    {
        var curve = FanCurve.Parse("""
            [
              { "temperatureC": 30, "dutyPercent": 40 },
              { "temperatureC": 50, "dutyPercent": 70 },
              { "temperatureC": 70, "dutyPercent": 95 }
            ]
            """);

        Check(curve.Evaluate(15) == 40 && curve.Evaluate(40) == 55 && curve.Evaluate(51) == 72 &&
            curve.Evaluate(85) == 95, "Interpolation and endpoint clamping");
        Reject<InvalidDataException>(() => FanCurve.Parse("[]"), "Empty curve");
        Reject<InvalidDataException>(() => FanCurve.Parse("""
            [{"temperatureC":30,"dutyPercent":40},{"temperatureC":30,"dutyPercent":60}]
            """), "Duplicate temperatures");
        Reject<InvalidDataException>(() => FanCurve.Parse("""
            [{"temperatureC":30,"dutyPercent":60},{"temperatureC":50,"dutyPercent":40}]
            """), "Decreasing duty");
        Reject<InvalidDataException>(() => FanCurve.Parse("""
            [{"temperatureC":30,"dutyPercent":40},{"temperatureC":50,"dutyPercent":101}]
            """), "Over-range duty");
        Reject<InvalidDataException>(() => FanCurve.Parse("""
            [{"temperatureC":30,"dutyPercent":40},{"temperatureC":50}]
            """), "Missing duty");
        Reject<InvalidDataException>(() => FanCurve.Parse("""
            [{"temperatureC":30,"dutyPercent":40,"unknown":true},{"temperatureC":50,"dutyPercent":60}]
            """), "Unknown field");
        Reject<InvalidDataException>(() => FanCurve.Create([new(double.NaN, 40), new(50, 60)]),
            "Reject a blank or invalid temperature from the graphical editor");
        var edited = FanCurve.Create([new(32.5, 40), new(60, 80)]);
        Check(FanCurve.Parse(edited.ToJson()).Points.SequenceEqual(edited.Points), "Edited curve JSON round-trip");
        Check(FanCommandOptions.Parse(["fans", "curve", "check", "curve.json"]) ==
            new FanCommandOptions(null, 0, "curve.json", null, true), "Read-only validation option");
        Check(FanCommandOptions.Parse(["fans", "curve", "ez-conn", "curve.json", "--count", "8"]) ==
            new FanCommandOptions(null, 0, "curve.json", 8), "Bounded curve option");
        Check(FanCommandOptions.Parse(["fans", "curve", "ez-conn", "curve.json", "--count", "0"]) is null,
            "Reject a zero sample count");

        var belowFirmware = new CurveFan();
        RunCurve(curve, belowFirmware, [30, 40, 44]);
        Check(belowFirmware.Writes.Count == 0 && belowFirmware.Restores == 0, "Firmware duty stays in charge at low demand");

        var rise = new CurveFan();
        RunCurve(curve, rise, [45, 50, 70, 81, 78]);
        Check(rise.Writes.SequenceEqual([70, 95, 100]) && rise.Restores == 1, "Rising curve and emergency full speed");

        var cool = new CurveFan();
        RunCurve(curve, cool, [70, 55, 55, 55, 55]);
        Check(cool.Writes.SequenceEqual([95, 77]) && cool.Restores == 2, "Cooling returns to firmware before a smaller boost");

        var jitter = new CurveFan();
        RunCurve(curve, jitter, [50, 51, 50, 51, 50]);
        Check(jitter.Writes.SequenceEqual([70]) && jitter.Restores == 1, "Small duty changes do not chatter");

        var hot = new CurveFan(94);
        RunCurve(curve, hot, [81, 78, 76]);
        Check(hot.Writes.SequenceEqual([100]) && hot.Restores == 1, "Emergency bypasses the normal startup margin");

        var recovered = new CurveFan();
        RunCurve(curve, recovered, [81, 79, 75, 75, 75, 75]);
        Check(recovered.Writes.SequenceEqual([100, 95]) && recovered.Restores == 2,
            "Emergency recovery releases to firmware before resuming the normal curve");

        var unavailable = new CurveFan();
        Reject<InvalidOperationException>(() => RunCurve(curve, unavailable, [null]), "Missing startup temperature");
        Check(unavailable.Writes.Count == 0 && unavailable.Restores == 0, "Missing startup temperature leaves firmware in charge");

        var lost = new CurveFan();
        Reject<InvalidOperationException>(() => RunCurve(curve, lost, [70, float.NaN]), "Lost temperature while active");
        Check(lost.Restores == 1 && lost.Read().Duty == 58, "Loss of temperature restores the original output");

        var stalled = new CurveFan { StallWhenSet = true };
        Reject<InvalidOperationException>(() => RunCurve(curve, stalled, [70, 70]), "Fan tachometer fails under an override");
        Check(stalled.Restores == 1 && stalled.Read().Rpm > 0, "A tachometer fault restores the original output");

        var unconfirmed = new CurveFan { IgnoreWrites = true };
        Reject<InvalidOperationException>(() => RunCurve(curve, unconfirmed, [70, 70]), "Unconfirmed duty readback");
        Check(unconfirmed.Restores == 1, "An unconfirmed write requests restoration");

        var cancelled = new CurveFan();
        Reject<OperationCanceledException>(() => RunCurve(
            curve, cancelled, [70, 70], _ => throw new OperationCanceledException()), "Cancellation");
        Check(cancelled.Restores == 1, "Cancellation restores the original output");

        var quiet = CoolingPreset.All[0];
        var standard = CoolingPreset.All[1];
        var performance = CoolingPreset.All[2];
        Check(quiet.Cpu.Evaluate(60) < standard.Cpu.Evaluate(60) &&
            standard.Cpu.Evaluate(60) < performance.Cpu.Evaluate(60), "Cooling presets are ordered by duty");
        Check(quiet.GpuDemand(70) == 75 && quiet.GpuDemand(null) == 0 && quiet.GpuDemand(130) == 0,
            "GPU demand uses plausible edge temperature");
        var gpuLoad = new CurveFan();
        FanCurveSession.Run(quiet.Cpu, gpuLoad, () => 45, 1, _ => { }, _ => { }, _ => { }, () => quiet.GpuDemand(70));
        Check(gpuLoad.Writes.SequenceEqual([75]) && gpuLoad.Restores == 1, "GPU heat can raise duty at low CPU temperature");
        var cpuEmergency = new CurveFan();
        FanCurveSession.Run(quiet.Cpu, cpuEmergency, () => 81, 1, _ => { }, _ => { }, _ => { },
            () => throw new InvalidOperationException("Emergency must take priority"));
        Check(cpuEmergency.Writes.SequenceEqual([100]) && cpuEmergency.Restores == 1,
            "CPU emergency bypasses the optional GPU source");

        Console.WriteLine("32 curve profile and thermal safety checks passed.");
    }

    private static void RunCurve(FanCurve curve, CurveFan fan, float?[] temperatures, Action<TimeSpan>? wait = null)
    {
        var readings = new Queue<float?>(temperatures);
        FanCurveSession.Run(curve, fan, readings.Dequeue, temperatures.Length, wait ?? (_ => { }), _ => { }, _ => { });
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException($"Curve check failed: {description}");
    }

    private static void Reject<T>(Action action, string description) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(T).Name}: {description}");
    }

    private sealed class CurveFan : IManualFanChannel
    {
        private readonly float baseline;
        private float current;

        internal CurveFan(float baseline = 58)
        {
            this.baseline = baseline;
            current = baseline;
        }

        internal List<int> Writes { get; } = [];
        internal int Restores { get; private set; }
        internal bool StallWhenSet { get; init; }
        internal bool IgnoreWrites { get; init; }

        public FanSample Read() => new(current, StallWhenSet && current != baseline ? 0 : 1000);

        public void SetDuty(int percent)
        {
            Writes.Add(percent);
            if (!IgnoreWrites)
                current = percent;
        }

        public void Restore()
        {
            current = baseline;
            Restores++;
        }
    }
}
