using RGfanboy.Discovery;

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
        var layout = new DisplayLayout(DisplayTemperature.GpuHotspot, DisplayTachometer.Pump, DisplayRing.GpuUsage, true, false);
        var gpuReading = new GpuReading("Radeon", 47, 65, 0, 63);
        var mixed = layout.CreateFrame(19, 4200, null, gpuReading, [new(1, "Pump Fan", new(75, 2210))]);
        Equal(new DisplayFrame(19, 4200, true, 65, 2210, true, false, 13), mixed);
        var mixedReport = mixed.Encode();
        Equal((byte)149, mixedReport[7]);
        Equal((byte)1, mixedReport[8]);
        Equal((byte)0, mixedReport[9]);
        Equal((byte)13, mixedReport[12]);
        Reject(mixed with { RingSegments = 21 });
        var rotation = new DisplayProgram(DisplayLayout.Gpu, DisplayLayout.Cooler, 10);
        Equal(true, rotation.NeedsBoard && rotation.NeedsGpu);
        Equal(DisplayLayout.Gpu, rotation.At(TimeSpan.FromMilliseconds(9999)));
        Equal(DisplayLayout.Cooler, rotation.At(TimeSpan.FromSeconds(10)));
        Equal(DisplayLayout.Gpu, rotation.At(TimeSpan.FromSeconds(20)));
        Equal((byte)0, (mixed with { RingSegments = 0 }).Encode()[12]);
        Console.WriteLine("32 display checks passed.");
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
