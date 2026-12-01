using RgFanboy.Discovery;

internal static class DisplayTests
{
    internal static void Run()
    {
        var cpu = new DisplayFrame(37, 4200, false, 54, 1064);
        byte[] report = cpu.Encode();
        Equal(64, report.Length);
        byte[] cpuPayload = [0x10, 0x01, 37, 0x10, 0x68, 0, 0, 54, 0, 5, 0x04, 0x28, 7, 0x0D];
        Equal(true, report.AsSpan(0, cpuPayload.Length).SequenceEqual(cpuPayload));
        Equal(true, report.Skip(cpuPayload.Length).All(value => value == 0));
        byte[] gpu = (cpu with { GpuTemperature = true, Celsius = 105, CpuLoad = 100, FanRpm = 0 }).Encode();
        Equal((byte)1, gpu[5]);
        Equal((byte)105, gpu[7]);
        Equal((byte)10, gpu[9]);
        Equal((byte)20, gpu[12]);
        Equal((byte)0, gpu[11]);
        Reject(cpu with { CpuLoad = 101 });
        Reject(cpu with { CpuMhz = 0 });
        Reject(cpu with { Celsius = -1 });
        Reject(cpu with { FanRpm = 10000 });
        Equal(40, CpuDisplayMetrics.CpuLoad(new(200, 300, 100), new(260, 365, 135)));
        Equal(null, CpuDisplayMetrics.CpuLoad(new(200, 300, 100), new(260, 310, 120)));
        Equal(null, CpuDisplayMetrics.CpuLoad(new(200, 300, 100), new(200, 300, 100)));
        Equal(new DisplayOptions(false, true, false, 3), DisplayOptions.Parse(["display", "watch", "--gpu", "--count", "3"]));
        Equal(new DisplayOptions(false, false, true, 3), DisplayOptions.Parse(["display", "watch", "--hwinfo", "--count", "3"]));
        Equal(null, DisplayOptions.Parse(["display", "watch", "--gpu", "--hwinfo"]));
        Equal(new DisplayOptions(true, false, false, null), DisplayOptions.Parse(["display", "info"]));
        Equal(null, DisplayOptions.Parse(["display", "watch", "--count", "0"]));
        Equal(null, DisplayOptions.Parse(["display", "watch", "--gpu", "--gpu"]));
        Console.WriteLine("21 display checks passed.");
    }

    private static void Reject(DisplayFrame frame)
    {
        try
        {
            frame.Encode();
        }
        catch (ArgumentOutOfRangeException)
        {
            return;
        }
        throw new InvalidOperationException("Expected the out-of-range display field to be rejected.");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }
}
