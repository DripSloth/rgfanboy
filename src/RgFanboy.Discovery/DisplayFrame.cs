using System.Buffers.Binary;

namespace RGfanboy.Discovery;

internal readonly record struct DisplayFrame(int CpuLoad, int CpuMhz, bool GpuTemperature, int Celsius, int FanRpm,
    bool Fahrenheit = false, bool ShowTemperatureBar = true, int? RingSegments = null)
{
    internal const int ReportLength = 64;
    internal int DisplayTemperature => InDisplayUnits(Celsius, Fahrenheit);
    internal int DisplayRingSegments => RingSegments ?? (CpuLoad + 2) / 5;
    internal int DisplayBarSegments => ShowTemperatureBar ? TemperatureSegments(Celsius) : 0;
    internal static int InDisplayUnits(int celsius, bool fahrenheit) => fahrenheit ? (int)Math.Round(celsius * 1.8 + 32) : celsius;
    internal static int TemperatureSegments(int celsius) => Math.Min(10, (celsius + 5) / 10);
    internal static int? TryRoundReading(double? value, int max) =>
        value is double reading && double.IsFinite(reading) && reading >= 0 && reading <= max ? (int)Math.Round(reading) : null;

    internal static int RoundReading(double? value, int max, string label)
    {
        return TryRoundReading(value, max)
            ?? throw new InvalidOperationException($"The {label} reading is unavailable or out of range.");
    }

    internal byte[] Encode()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(CpuLoad);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(CpuLoad, 100);
        ArgumentOutOfRangeException.ThrowIfLessThan(CpuMhz, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(CpuMhz, 9999);
        ArgumentOutOfRangeException.ThrowIfNegative(Celsius);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Celsius, 125);
        ArgumentOutOfRangeException.ThrowIfNegative(FanRpm);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(FanRpm, 9999);
        ArgumentOutOfRangeException.ThrowIfNegative(DisplayRingSegments);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(DisplayRingSegments, 20);

        // Report layout observed on the Core Nex Digital, VID 2516 PID 0234.
        // See the protocol reference in the project brief.
        var report = new byte[ReportLength];
        report[0] = 0x10;
        report[1] = 0x01;
        report[2] = (byte)CpuLoad;
        BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(3), (ushort)CpuMhz);
        report[5] = GpuTemperature ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(6), (ushort)DisplayTemperature);
        report[8] = Fahrenheit ? (byte)1 : (byte)0;
        report[9] = (byte)DisplayBarSegments;
        BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(10), (ushort)FanRpm);
        report[12] = (byte)DisplayRingSegments;
        report[13] = 0x0D;
        return report;
    }
}
