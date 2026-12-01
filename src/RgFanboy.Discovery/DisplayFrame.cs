using System.Buffers.Binary;

namespace RgFanboy.Discovery;

internal readonly record struct DisplayFrame(int CpuLoad, int CpuMhz, bool GpuTemperature, int Celsius, int FanRpm)
{
    internal const int ReportLength = 64;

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

        // Report layout observed on the Core Nex Digital, VID 2516 PID 0234.
        // See the protocol reference in the project brief.
        var report = new byte[ReportLength];
        report[0] = 0x10;
        report[1] = 0x01;
        report[2] = (byte)CpuLoad;
        BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(3), (ushort)CpuMhz);
        report[5] = GpuTemperature ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(6), (ushort)Celsius);
        report[9] = (byte)Math.Min(10, (Celsius + 5) / 10);
        BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(10), (ushort)FanRpm);
        report[12] = (byte)((CpuLoad + 2) / 5);
        report[13] = 0x0D;
        return report;
    }
}
