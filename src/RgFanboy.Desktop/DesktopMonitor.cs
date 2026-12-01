using RgFanboy.Discovery;

namespace RgFanboy_Desktop;

internal sealed record MonitorSample(GpuReading? Gpu, double? CpuCelsius, double? CaseRpm,
    double? CpuFanRpm, string BoardSource, string? GpuError);

internal static class DesktopMonitor
{
    internal static void Run(bool live, bool directBoard, Func<AmdGpuSensors> openGpu,
        Action<MonitorSample> report, CancellationToken cancellation)
    {
        string? gpuError = null;
        var gpu = TryOpenGpu();
        using var tracking = live ? gpu?.Track() : null;
        using var board = directBoard ? MotherboardFans.Open(includeCpu: true) : null;
        var readCpu = board?.OpenCpuTemperature();
        var readCpuFan = board?.OpenCpuFanRpm();
        var ezConnect = board?.OpenEzConnect();

        if (live && gpu is not null && cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(2)))
            return;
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

            if (board is not null)
            {
                report(new(current, readCpu?.Invoke(), ezConnect?.Read().Rpm, readCpuFan?.Invoke(), "PawnIO", gpuError));
            }
            else
            {
                try
                {
                    var shared = HwinfoSensors.Read();
                    report(new(current, shared.CpuTemperature,
                        shared.Fans.FirstOrDefault(fan => fan.Label == "EZ Conn")?.Rpm,
                        shared.Fans.FirstOrDefault(fan => fan.Label == "CPU")?.Rpm, "HWiNFO shared memory", gpuError));
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    string status = error is FileNotFoundException
                        ? "Enable HWiNFO shared memory for CPU temperature and motherboard RPM."
                        : $"HWiNFO · {error.Message}";
                    report(new(current, null, null, null, status, gpuError));
                }
            }
        }
        while (live && !cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(2)));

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
}
