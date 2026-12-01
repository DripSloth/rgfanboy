using RgFanboy.Discovery;

namespace RgFanboy_Desktop;

internal sealed record MonitorSample(GpuReading? Gpu, double? CpuCelsius, double? CaseRpm,
    double? CpuFanRpm, string BoardSource, string? GpuError);

internal sealed class DesktopMonitor(bool directBoard)
{
    private readonly object boardGate = new();
    private MotherboardFans? board;
    private Func<float?>? readCpu;
    private Func<float?>? readCpuFan;
    private IManualFanChannel? ezConnect;
    private bool boardInUse;
    private string? boardError;

    // Closing the read session before another PawnIO operation prevents competing
    // controller instances and leaves the fan command's restoration path in charge.
    internal void UseBoard(Action work)
    {
        lock (boardGate)
        {
            CloseBoard();
            boardInUse = true;
        }
        try
        {
            work();
        }
        finally
        {
            lock (boardGate)
            {
                boardError = null;
                boardInUse = false;
            }
        }
    }

    private void CloseBoard()
    {
        var previous = board;
        board = null;
        readCpu = null;
        readCpuFan = null;
        ezConnect = null;
        previous?.Dispose();
    }

    internal void Run(bool live, Func<AmdGpuSensors> openGpu,
        Action<MonitorSample> report, CancellationToken cancellation)
    {
        string? gpuError = null;
        var gpu = TryOpenGpu();
        using var tracking = live ? gpu?.Track() : null;
        try
        {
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

            report(ReadBoard(current, gpuError));
        }
        while (live && !cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            lock (boardGate)
            {
                CloseBoard();
                boardError = null;
            }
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
    }

    private MonitorSample ReadBoard(GpuReading? gpu, string? gpuError)
    {
        string? directStatus = null;
        if (directBoard)
        {
            lock (boardGate)
            {
                if (!boardInUse && boardError is null)
                {
                    try
                    {
                        if (board is null)
                        {
                            board = MotherboardFans.Open(includeCpu: true);
                            readCpu = board.OpenCpuTemperature();
                            readCpuFan = board.OpenCpuFanRpm();
                            ezConnect = board.OpenEzConnect();
                        }
                        return new(gpu, readCpu!(), ezConnect!.Read().Rpm, readCpuFan!(), "PawnIO", gpuError);
                    }
                    catch (Exception error) when (error is IOException or InvalidOperationException or
                        UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                    {
                        boardError = $"PawnIO · {error.Message}";
                        CloseBoard();
                    }
                }
                directStatus = boardInUse ? "Motherboard readings paused during direct hardware control." : boardError;
            }
        }
        try
        {
            var shared = HwinfoSensors.Read();
            return new(gpu, shared.CpuTemperature, shared.Fans.FirstOrDefault(fan => fan.Label == "EZ Conn")?.Rpm,
                shared.Fans.FirstOrDefault(fan => fan.Label == "CPU")?.Rpm, "HWiNFO shared memory", gpuError);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new(gpu, null, null, null, directStatus ?? (error is FileNotFoundException
                ? "Enable HWiNFO shared memory for CPU temperature and motherboard RPM." : $"HWiNFO · {error.Message}"), gpuError);
        }
    }
}
