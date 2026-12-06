using RGfanboy.Discovery;
using System.Buffers.Binary;
using System.Text;

Equal(@"USB\VID_2516&PID_0234", UsbDevice.HardwareIdFrom(@"USB\VID_2516&PID_0234\EXAMPLE_SERIAL"));
Equal(@"USB\VID_1234&PID_0001&MI_07", UsbDevice.HardwareIdFrom(@"USB\VID_1234&PID_0001&MI_07\PORT"));
Equal(null, UsbDevice.HardwareIdFrom(@"USB\ROOT_HUB30\PORT"));
Equal(null, UsbDevice.HardwareIdFrom(@"HID\VID_1234&PID_0001\PORT"));
Equal(null, UsbDevice.HardwareIdFrom(@"USB\VID_1234\PORT"));

var validZero = new GpuReading("Example discrete GPU", 41, 46, 0);
Equal("Example discrete GPU: edge 41 °C, hotspot 46 °C, fan 0 RPM", validZero.ToString());

var unavailable = new GpuReading("Example integrated GPU", 36, null, null);
Equal("Example integrated GPU: edge 36 °C, hotspot unavailable, fan unavailable", unavailable.ToString());

if (!new GpuReading("Example idle GPU", null, null, 0).HasValue)
    throw new InvalidOperationException("An available 0 RPM must count as a sensor reading.");

if (new GpuReading("Example unplugged GPU", null, null, null).HasValue)
    throw new InvalidOperationException("Unavailable metrics must not count as sensor readings.");

Equal(SensorRunOptions.Snapshot, SensorRunOptions.Parse(["sensors"]));
Equal(new SensorRunOptions(true, null), SensorRunOptions.Parse(["sensors", "--watch"]));
Equal(new SensorRunOptions(true, 3), SensorRunOptions.Parse(["sensors", "--watch", "--count", "3"]));
Equal(new SensorRunOptions(true, 1), SensorRunOptions.Parse(["sensors", "--watch", "--count", "1"]));
Equal(null, SensorRunOptions.Parse(["sensors", "--count", "3"]));
Equal(null, SensorRunOptions.Parse(["sensors", "--watch", "--count"]));
Equal(null, SensorRunOptions.Parse(["sensors", "--watch", "--count", "0"]));
Equal(null, SensorRunOptions.Parse(["sensors", "--watch", "--count", "-1"]));
Equal(null, SensorRunOptions.Parse(["sensors", "--watch", "--count", "2147483648"]));
Equal(null, SensorRunOptions.Parse(["sensors", "--watch", "--count", "2e3"]));
Equal(null, SensorRunOptions.Parse(["sensors", "--watch", "--count", "3", "--watch"]));
Equal(new SensorRunOptions(false, 1, true), SensorRunOptions.Parse(["sensors", "--hwinfo"]));
Equal(new SensorRunOptions(true, 2, true), SensorRunOptions.Parse(["sensors", "--hwinfo", "--watch", "--count", "2"]));

var now = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000);
byte[] data = MakeHwinfoSample(now);
var board = HwinfoData.Parse(data, now);
Equal(now, board.SampledAt);
Equal(45.375, board.CpuTemperature);
Equal(3, board.Fans.Count);
Equal(new BoardFan("CPU", 948), board.Fans[0]);
Equal(new BoardFan("PUMP SYS1", 2409), board.Fans[1]);
Equal(new BoardFan("EZ Conn", 0), board.Fans[2]);
Reject(() => HwinfoData.Parse(data, now.AddSeconds(60)));
Reject(() => HwinfoData.Parse(data.AsSpan(0, data.Length - 1), now));
var invalid = (byte[])data.Clone();
BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(40), int.MaxValue);
Reject(() => HwinfoData.Parse(invalid, now));
var stopped = (byte[])data.Clone();
"DAED"u8.CopyTo(stopped);
Reject(() => HwinfoData.Parse(stopped, now));

Equal(new FanCommandOptions(null, 0), FanCommandOptions.Parse(["fans", "list"]));
Equal(new FanCommandOptions(100, 8), FanCommandOptions.Parse(["fans", "set", "ez-conn", "100", "--seconds", "8"]));
Equal(null, FanCommandOptions.Parse(["fans", "set", "cpu", "100", "--seconds", "8"]));
Equal(null, FanCommandOptions.Parse(["fans", "set", "ez-conn", "101", "--seconds", "8"]));
Equal(null, FanCommandOptions.Parse(["fans", "set", "ez-conn", "100", "--seconds", "31"]));
Equal(null, FanCommandOptions.Parse(["fans", "set", "ez-conn", "100", "--seconds", "0"]));

var fan = new TestFan(58, 1061);
var result = ManualFanHold.Run(fan, 100, TimeSpan.FromSeconds(8), _ => { }, _ => { });
Equal(new FanSample(58, 1061), result.Before);
Equal(new FanSample(100, 1800), result.During);
Equal(new FanSample(58, 1061), result.After);
Equal(1, fan.RestoreCalls);

var slowFan = new TestFan(58, 1061) { RestoreLagReads = 4 };
Equal(new FanSample(58, 1061), ManualFanHold.Run(
    slowFan, 100, TimeSpan.FromSeconds(8), _ => { }, _ => { }).After);

var cancelledFan = new TestFan(58, 1061);
RejectOperation<OperationCanceledException>(() => ManualFanHold.Run(
    cancelledFan, 100, TimeSpan.FromSeconds(8), _ => throw new OperationCanceledException(), _ => { }));
Equal(1, cancelledFan.RestoreCalls);

var failingFan = new TestFan(58, 1061) { FailApply = true };
RejectOperation<InvalidOperationException>(() => ManualFanHold.Run(
    failingFan, 100, TimeSpan.FromSeconds(8), _ => { }, _ => { }));
Equal(1, failingFan.RestoreCalls);

var ignoredFan = new TestFan(58, 1061) { IgnoreApply = true };
RejectOperation<InvalidOperationException>(() => ManualFanHold.Run(
    ignoredFan, 100, TimeSpan.FromSeconds(8), _ => { }, _ => { }));
Equal(1, ignoredFan.RestoreCalls);

var unreadableFan = new TestFan(58, null);
RejectOperation<InvalidOperationException>(() => ManualFanHold.Run(
    unreadableFan, 100, TimeSpan.FromSeconds(8), _ => { }, _ => { }));
Equal(0, unreadableFan.SetCalls);

var lowerDutyFan = new TestFan(84, 1430);
RejectOperation<InvalidOperationException>(() => ManualFanHold.Run(
    lowerDutyFan, 80, TimeSpan.FromSeconds(8), _ => { }, _ => { }));
Equal(0, lowerDutyFan.SetCalls);

var noRestore = new TestFan(58, 1061) { FailRestore = true };
RejectOperation<InvalidOperationException>(() => ManualFanHold.Run(
    noRestore, 100, TimeSpan.FromSeconds(8), _ => { }, _ => { }));

Console.WriteLine("54 discovery and fan-control checks passed.");
CurveTests.Run();
RgbTests.Run();
DisplayTests.Run();
ProfileTests.Run();
DesktopPresentationTests.Run();

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected '{expected}' but got '{actual}'.");
}

static void Reject(Action read)
{
    try
    {
        read();
    }
    catch (InvalidDataException)
    {
        return;
    }

    throw new InvalidOperationException("Invalid shared sensor data was accepted.");
}

static void RejectOperation<T>(Action operation) where T : Exception
{
    try
    {
        operation();
    }
    catch (T)
    {
        return;
    }

    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

static byte[] MakeHwinfoSample(DateTimeOffset time)
{
    const int groupOffset = 48;
    const int groupStride = 392;
    const int groupCount = 3;
    const int readingOffset = groupOffset + groupStride * groupCount;
    const int readingStride = 460;
    const int readingCount = 6;
    var data = new byte[readingOffset + readingStride * readingCount];

    "HWiS"u8.CopyTo(data);
    WriteInt(4, 2);
    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(12), time.ToUnixTimeSeconds());
    WriteInt(20, groupOffset);
    WriteInt(24, groupStride);
    WriteInt(28, groupCount);
    WriteInt(32, readingOffset);
    WriteInt(36, readingStride);
    WriteInt(40, readingCount);
    WriteInt(44, 2000);
    WriteText(groupOffset + 8, "CPU [#0]: AMD Ryzen 7 7800X3D: Enhanced");
    WriteText(groupOffset + groupStride + 8, "MSI MAG B850 TOMAHAWK MAX WIFI (MS-7E62) (Nuvoton NCT6687D)");
    WriteText(groupOffset + groupStride * 2 + 8, "AMD Radeon RX 7800 XT");

    WriteReading(0, 1, 0, "CPU (Tctl/Tdie)", 45.375);
    WriteReading(1, 3, 1, "CPU", 948);
    WriteReading(2, 3, 1, "PUMP SYS1", 2409);
    WriteReading(3, 3, 1, "EZ Conn", 0);
    WriteReading(4, 3, 2, "GPU Fan", 913);
    WriteReading(5, 3, 1, "Invalid", double.NaN);
    return data;

    void WriteInt(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);

    void WriteText(int offset, string value) => Encoding.ASCII.GetBytes(value, data.AsSpan(offset));

    void WriteReading(int index, int type, int groupIndex, string label, double value)
    {
        int position = readingOffset + readingStride * index;
        WriteInt(position, type);
        WriteInt(position + 4, groupIndex);
        WriteText(position + 12, label);
        BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(position + 284), value);
    }
}

sealed class TestFan(float duty, float? rpm) : IManualFanChannel
{
    private FanSample state = new(duty, rpm);
    private int remainingRestoreReads;
    internal int SetCalls { get; private set; }
    internal int RestoreCalls { get; private set; }
    internal bool FailApply { get; init; }
    internal bool IgnoreApply { get; init; }
    internal bool FailRestore { get; init; }
    internal int RestoreLagReads { get; init; }

    public FanSample Read()
    {
        if (remainingRestoreReads > 0 && --remainingRestoreReads == 0)
            state = new FanSample(duty, rpm);

        return state;
    }

    public void SetDuty(int percent)
    {
        SetCalls++;
        if (IgnoreApply)
            return;

        state = new FanSample(percent, 1800);
        if (FailApply)
            throw new InvalidOperationException("Simulated driver failure after a write.");
    }

    public void Restore()
    {
        RestoreCalls++;
        if (FailRestore)
            return;

        remainingRestoreReads = RestoreLagReads + 1;
        if (RestoreLagReads == 0)
            state = new FanSample(duty, rpm);
    }
}
