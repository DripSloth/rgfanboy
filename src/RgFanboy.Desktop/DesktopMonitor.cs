using System.ComponentModel;
using System.Diagnostics;
using RGfanboy.Discovery;

namespace RGfanboy_Desktop;

internal sealed record MonitorSample(GpuReading? Gpu, double? CpuCelsius, double? CaseRpm,
    double? CpuFanRpm, string BoardSource, string? GpuError);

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
        Func<float?>? readCpuFan = null;
        IManualFanChannel? ezConnect = null;
        string boardStatus = "Restart as administrator for CPU temperature and motherboard RPM.";
        long lastBoardFailure = 0;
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
            report(ReadBoard(current));
        }
        while (live && !cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(2)));

        MonitorSample ReadBoard(GpuReading? current)
        {
            if (directBoard && (lastBoardFailure == 0 || Stopwatch.GetElapsedTime(lastBoardFailure) >= TimeSpan.FromSeconds(10)))
            {
                try
                {
                    var source = OpenBoard();
                    readCpu ??= source.OpenCpuTemperature();
                    readCpuFan ??= source.OpenCpuFanRpm();
                    ezConnect ??= source.OpenEzConnect();
                    var reading = new MonitorSample(current, readCpu(), ezConnect.Read().Rpm, readCpuFan(), "PawnIO", gpuError);
                    lastBoardFailure = 0;
                    return reading;
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or Win32Exception)
                {
                    lastBoardFailure = Stopwatch.GetTimestamp();
                    boardStatus = error.Message;
                }
            }
            return new(current, null, null, null, boardStatus, gpuError);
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
