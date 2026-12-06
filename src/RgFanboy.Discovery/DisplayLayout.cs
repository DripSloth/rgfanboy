namespace RGfanboy.Discovery;

internal enum DisplayTemperature { Cpu, GpuEdge, GpuHotspot }
internal enum DisplayTachometer { Cpu, Gpu, Pump, EzConnect }
internal enum DisplayRing { CpuUsage, GpuUsage, Temperature, Off }

internal sealed record DisplayLayout(DisplayTemperature Temperature, DisplayTachometer Tachometer, DisplayRing Ring,
    bool Fahrenheit = false, bool TemperatureBar = true)
{
    internal static DisplayLayout Gpu { get; } = new(DisplayTemperature.GpuEdge, DisplayTachometer.Gpu, DisplayRing.CpuUsage);
    internal static DisplayLayout Cpu { get; } = new(DisplayTemperature.Cpu, DisplayTachometer.Cpu, DisplayRing.CpuUsage);
    internal static DisplayLayout Cooler { get; } = new(DisplayTemperature.Cpu, DisplayTachometer.Pump, DisplayRing.Temperature);

    internal bool NeedsBoard => Temperature == DisplayTemperature.Cpu || Tachometer != DisplayTachometer.Gpu;
    internal bool NeedsGpu => Temperature != DisplayTemperature.Cpu || Tachometer == DisplayTachometer.Gpu || Ring == DisplayRing.GpuUsage;

    internal double? ReadTemperature(double? cpuTemperature, GpuReading? gpu) => Temperature switch
        {
            DisplayTemperature.Cpu => cpuTemperature,
            DisplayTemperature.GpuEdge => gpu?.EdgeCelsius,
            DisplayTemperature.GpuHotspot => gpu?.HotspotCelsius,
            _ => throw new ArgumentOutOfRangeException(nameof(Temperature))
        };

    internal string FanName => Tachometer switch
    {
        DisplayTachometer.Cpu => "CPU Fan",
        DisplayTachometer.Gpu => "GPU fan",
        DisplayTachometer.Pump => "Pump Fan",
        DisplayTachometer.EzConnect => "EZ-Connect Fan",
        _ => throw new ArgumentOutOfRangeException(nameof(Tachometer))
    };

    internal double? ReadRpm(GpuReading? gpu, FanHeaderReading[] fans) => Tachometer == DisplayTachometer.Gpu
        ? gpu?.FanRpm : fans.SingleOrDefault(fan => fan.Name == FanName)?.Sample.Rpm;

    internal DisplayFrame CreateFrame(int cpuUsage, int clock, double? cpuTemperature, GpuReading? gpu, FanHeaderReading[] fans)
    {
        int celsius = DisplayFrame.RoundReading(ReadTemperature(cpuTemperature, gpu), 125, $"{Temperature} temperature");
        int? ring = Ring switch
        {
            DisplayRing.CpuUsage => null,
            DisplayRing.GpuUsage => (DisplayFrame.RoundReading(gpu?.UsagePercent, 100, "GPU usage") + 2) / 5,
            DisplayRing.Temperature => Math.Min(20, (celsius + 2) / 5),
            DisplayRing.Off => 0,
            _ => throw new ArgumentOutOfRangeException(nameof(Ring))
        };
        return new DisplayFrame(cpuUsage, clock, Temperature != DisplayTemperature.Cpu, celsius,
            DisplayFrame.RoundReading(ReadRpm(gpu, fans), 9999, FanName + " RPM"), Fahrenheit, TemperatureBar, ring);
    }
}

internal sealed record DisplayProgram(DisplayLayout First, DisplayLayout? Alternate, int IntervalSeconds)
{
    internal bool NeedsBoard => First.NeedsBoard || Alternate?.NeedsBoard == true;
    internal bool NeedsGpu => First.NeedsGpu || Alternate?.NeedsGpu == true;
    internal DisplayLayout At(TimeSpan elapsed) => Alternate is not null && (long)(elapsed.TotalSeconds / IntervalSeconds) % 2 == 1
        ? Alternate : First;
}
