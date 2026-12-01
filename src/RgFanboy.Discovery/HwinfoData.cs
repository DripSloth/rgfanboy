using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace RgFanboy.Discovery;

internal sealed record BoardFan(string Label, double Rpm);

internal sealed record BoardSnapshot(DateTimeOffset SampledAt, double? CpuTemperature, IReadOnlyList<BoardFan> Fans);

internal static class HwinfoData
{
    internal const int HeaderSize = 48;
    private const int MaximumSnapshotSize = 4 * 1024 * 1024;
    private const int Temperature = 1;
    private const int Fan = 3;
    private const string TargetCpu = "AMD Ryzen 7 7800X3D:";
    private const string TargetBoard = "MSI MAG B850 TOMAHAWK MAX WIFI (MS-7E62)";
    private const string CpuTemperatureLabel = "CPU (Tctl/Tdie)";

    internal static int SnapshotSize(ReadOnlySpan<byte> header, long capacity) => Layout(header, capacity).Length;

    internal static BoardSnapshot Parse(ReadOnlySpan<byte> data, DateTimeOffset now)
    {
        var layout = Layout(data, data.Length);
        long sampleSeconds = ReadInt64LittleEndian(data[12..]);
        long currentSeconds = now.ToUnixTimeSeconds();
        uint pollingMilliseconds = ReadUInt32LittleEndian(data[44..]);
        long freshnessSeconds = Math.Max(10, (3L * pollingMilliseconds + 999) / 1000);

        if (sampleSeconds < currentSeconds - freshnessSeconds || sampleSeconds > currentSeconds + 5)
            throw new InvalidDataException("The HWiNFO sensor sample is stale or has an invalid time.");

        // Use original names so HWiNFO display aliases do not affect hardware attribution.
        var groups = new string[layout.Groups.Count];
        for (int i = 0; i < groups.Length; i++)
            groups[i] = OriginalText(data.Slice(layout.Groups.Position(i) + 8, 128));

        double? cpuTemperature = null;
        var fans = new List<BoardFan>();
        for (int i = 0; i < layout.Readings.Count; i++)
        {
            ReadOnlySpan<byte> reading = data[layout.Readings.Position(i)..];
            int type = ReadInt32LittleEndian(reading);
            uint groupIndex = ReadUInt32LittleEndian(reading[4..]);
            if (type is not (Temperature or Fan) || groupIndex >= groups.Length)
                continue;

            double value = ReadDoubleLittleEndian(reading[284..]);
            if (!double.IsFinite(value))
                continue;

            string group = groups[groupIndex];
            string label = OriginalText(reading.Slice(12, 128));
            if (type == Temperature && group.Contains(TargetCpu, StringComparison.OrdinalIgnoreCase) &&
                label == CpuTemperatureLabel)
            {
                cpuTemperature = value;
            }
            else if (type == Fan && group.StartsWith(TargetBoard, StringComparison.OrdinalIgnoreCase) &&
                     value >= 0 && label.Length > 0)
            {
                fans.Add(new BoardFan(label, value));
            }
        }

        return new BoardSnapshot(DateTimeOffset.FromUnixTimeSeconds(sampleSeconds), cpuTemperature, fans);
    }

    private static (Section Groups, Section Readings, int Length) Layout(ReadOnlySpan<byte> header, long capacity)
    {
        if (header.Length < HeaderSize || !header[..4].SequenceEqual("HWiS"u8))
            throw new InvalidDataException("HWiNFO is not publishing an active sensor snapshot.");

        if (ReadUInt32LittleEndian(header[4..]) != 2)
            throw new InvalidDataException("The HWiNFO shared-memory format is unsupported. Expected version 2.");

        // The SM2 header supplies offsets and strides. Copy only the validated used portion.
        long limit = Math.Min(capacity, MaximumSnapshotSize);
        var groups = ReadSection(header[20..], 264, limit);
        var readings = ReadSection(header[32..], 316, limit);
        if (groups.Count != 0 && readings.Count != 0 &&
            groups.Offset < readings.End && readings.Offset < groups.End)
        {
            throw new InvalidDataException("The HWiNFO sensor sections overlap.");
        }

        return (groups, readings, Math.Max(groups.End, readings.End));
    }

    private static Section ReadSection(ReadOnlySpan<byte> fields, int minimumStride, long limit)
    {
        int offset = ReadInt32LittleEndian(fields);
        int stride = ReadInt32LittleEndian(fields[4..]);
        int count = ReadInt32LittleEndian(fields[8..]);
        if (offset < HeaderSize || stride < minimumStride || count < 0 || offset + (long)count * stride > limit)
            throw new InvalidDataException("A HWiNFO sensor section exceeds the supported snapshot bounds.");

        return new Section(offset, stride, count);
    }

    private static string OriginalText(ReadOnlySpan<byte> text)
    {
        int end = text.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end >= 0 ? text[..end] : text).Trim();
    }

    private readonly record struct Section(int Offset, int Stride, int Count)
    {
        internal int Position(int index) => Offset + index * Stride;
        internal int End => Position(Count);
    }
}
