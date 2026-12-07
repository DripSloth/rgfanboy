using System.ComponentModel;
using System.Diagnostics;
using RGfanboy.Discovery;

namespace RGfanboy_Desktop;

internal sealed record MonitorSample(GpuReading? Gpu, double? CpuCelsius, int? CpuUsage,
    FanHeaderReading[] Fans, string BoardSource, string? GpuError, int? CpuClockMhz = null,
    MonitorUsbDevices? Usb = null)
{
    internal FanSample? CaseFan => Fans.FirstOrDefault(fan => fan.Name == "EZ-Connect Fan")?.Sample;
    internal double? CpuFanRpm => Fans.FirstOrDefault(fan => fan.Name == "CPU Fan")?.Sample.Rpm;
}

internal sealed record MonitorUsbDevices(bool Lighting, bool Display)
{
    internal static MonitorUsbDevices Read()
    {
        var present = WindowsUsb.ReadPresentHardwareIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(present.Contains(@"USB\VID_0DB0&PID_0076"), present.Contains(@"USB\VID_2516&PID_0234"));
    }
}

internal sealed class DesktopMonitor(bool directBoard) : IDisposable
{
    private readonly object boardGate = new();
    private MotherboardFans? board;

    // Desktop controls borrow this connection. The window closes it after
    // monitoring, fan restoration and the display session have all finished.
    internal MotherboardFans OpenBoard()
    {
        lock (boardGate)
        {
            if (!directBoard)
                throw new InvalidOperationException("Restart RGfanboy as administrator for direct motherboard access.");
            if (board is not null)
                return board;
            if (!MotherboardFans.PawnIoInstalled)
                throw new InvalidOperationException("Install the official signed PawnIO driver for CPU and fan readings.");
            return board = MotherboardFans.Open(includeCpu: true);
        }
    }

    public void Dispose()
    {
        lock (boardGate)
        {
            board?.Dispose();
            board = null;
        }
    }

    internal void Run(bool live, Func<AmdGpuSensors> openGpu,
        Action<MonitorSample> report, CancellationToken cancellation)
    {
        string? gpuError = null;
        var gpu = TryOpenGpu();
        using var tracking = live ? TryTrackGpu() : null;
        Func<float?>? readCpu = null;
        string boardStatus = "Restart as administrator for CPU temperature and motherboard RPM.";
        long lastBoardFailure = 0;
        long usbChecked = 0;
        MonitorUsbDevices? usb = null;
        CpuDisplayMetrics? cpuMetrics;
        try { cpuMetrics = new(); }
        catch (InvalidOperationException) { cpuMetrics = null; }
        var before = CpuDisplayMetrics.ReadTimes();
        if (!live && cancellation.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(250)))
            cancellation.ThrowIfCancellationRequested();
        do
        {
            cancellation.ThrowIfCancellationRequested();
            GpuReading? current = null;
            try
            {
                var readings = gpu?.Read();
                current = readings?.FirstOrDefault(reading => reading.Name.Contains("RX 7800 XT", StringComparison.OrdinalIgnoreCase))
                    ?? readings?.FirstOrDefault(reading => reading.HasValue);
                if (gpu is not null)
                    gpuError = current?.HasValue == true ? null : "The AMD driver reported no available GPU readings.";
            }
            catch (InvalidOperationException error)
            {
                gpuError = error.Message;
            }
            var after = CpuDisplayMetrics.ReadTimes();
            int? cpuUsage = CpuDisplayMetrics.CpuLoad(before, after);
            before = after;
            int? clock;
            try { clock = cpuMetrics?.ReadClock(); }
            catch (InvalidOperationException) { clock = null; }
            if (usbChecked == 0 || Stopwatch.GetElapsedTime(usbChecked) >= TimeSpan.FromSeconds(8))
            {
                usbChecked = Stopwatch.GetTimestamp();
                try { usb = MonitorUsbDevices.Read(); }
                catch (InvalidOperationException) { usb = null; }
            }
            report(ReadBoard(current, cpuUsage) with { CpuClockMhz = clock, Usb = usb });
        }
        while (live && !cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(2)));

        MonitorSample ReadBoard(GpuReading? current, int? cpuUsage)
        {
            if (directBoard && (lastBoardFailure == 0 || Stopwatch.GetElapsedTime(lastBoardFailure) >= TimeSpan.FromSeconds(10)))
            {
                try
                {
                    var source = OpenBoard();
                    var fans = source.ReadHeaders();
                    float? cpuTemperature = null;
                    string status = "PawnIO";
                    try
                    {
                        readCpu ??= source.OpenCpuTemperature();
                        cpuTemperature = readCpu();
                        if (cpuTemperature is null)
                            status = "PawnIO · CPU temperature unavailable";
                    }
                    catch (InvalidOperationException error)
                    {
                        status = $"PawnIO · {error.Message}";
                    }
                    var reading = new MonitorSample(current, cpuTemperature, cpuUsage, fans, status, gpuError);
                    lastBoardFailure = 0;
                    return reading;
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or Win32Exception)
                {
                    lastBoardFailure = Stopwatch.GetTimestamp();
                    boardStatus = error.Message;
                }
            }
            return new(current, null, cpuUsage, [], boardStatus, gpuError);
        }

        AmdGpuSensors? TryOpenGpu()
        {
            try
            {
                return openGpu();
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
            {
                gpuError = "AMD ADLX telemetry is unavailable.";
                return null;
            }
        }

        IDisposable? TryTrackGpu()
        {
            try
            {
                return gpu?.Track();
            }
            catch (InvalidOperationException)
            {
                // Current GPU readings are still available without history tracking.
                return null;
            }
        }
    }
}
