using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace RGfanboy.Discovery;

internal sealed record DisplayOptions(bool Info, bool UseGpu, bool UseHwinfo, int? Count)
{
    internal static DisplayOptions? Parse(string[] args)
    {
        if (args is ["display", "info"])
            return new(true, false, false, null);
        if (args is not ["display", "watch", ..])
            return null;

        bool gpu = false;
        bool hwinfo = false;
        int? limit = null;
        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--gpu" when !gpu:
                    gpu = true;
                    break;
                case "--hwinfo" when !hwinfo:
                    hwinfo = true;
                    break;
                case "--count" when limit is null && i + 1 < args.Length &&
                    int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int count) && count > 0:
                    limit = count;
                    i++;
                    break;
                default:
                    return null;
            }
        }

        return gpu && hwinfo ? null : new(false, gpu, hwinfo, limit);
    }
}

[SupportedOSPlatform("windows")]
internal static class DisplayCommands
{
    internal static int Run(DisplayOptions options)
    {
        try
        {
            if (!options.Info)
                return Watch(options);

            var info = WindowsAioDisplay.Inspect();
            Console.WriteLine($"{AioDisplayInfo.ProductName} (2516:0234, USB HID version 0x{info.Version:X4})");
            Console.WriteLine($"Usage: 0x{info.UsagePage:X4}:0x{info.Usage:X4}");
            Console.WriteLine($"Report lengths: input {info.InputLength}, output {info.OutputLength}, feature {info.FeatureLength} bytes");
            Console.WriteLine(info.SupportsWrites ? "Verified display report layout." : "Display writes unavailable for this device revision.");
            return 0;
        }
        catch (FileNotFoundException) when (options.UseHwinfo)
        {
            Console.Error.WriteLine("HWiNFO shared memory is unavailable. Open HWiNFO Sensors and enable Shared Memory Support.");
            return 1;
        }
        catch (Exception error) when (options.UseGpu && error is DllNotFoundException or EntryPointNotFoundException)
        {
            Console.Error.WriteLine("The AMD graphics driver does not expose the required ADLX telemetry.");
            return 1;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or Win32Exception)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static int Watch(DisplayOptions options)
    {
        using var cancelled = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, request) =>
        {
            request.Cancel = true;
            cancelled.Cancel();
        };
        Console.CancelKeyPress += stop;
        try
        {
            Stream(options, () => Console.WriteLine("Cooler Master display telemetry. Press Ctrl+C to stop."),
                frame => Console.WriteLine(FormatFrame(frame)), cancelled.Token);
            return 0;
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
        {
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= stop;
        }
    }

    internal static void Stream(DisplayOptions options, Action started, Action<DisplayFrame> report,
        CancellationToken cancellation, AmdGpuSensors? sharedGpu = null, Func<MotherboardFans>? openSharedBoard = null)
    {
        if (!options.UseHwinfo && !options.UseGpu)
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                throw new InvalidOperationException("Direct motherboard telemetry requires an elevated terminal and PawnIO. Use --hwinfo for the shared memory backend.");
        }

        cancellation.ThrowIfCancellationRequested();
        using var display = WindowsAioDisplay.Open();
        bool useBoard = !options.UseHwinfo && !options.UseGpu;
        using var ownBoard = useBoard && openSharedBoard is null ? MotherboardFans.Open(includeCpu: true) : null;
        var board = useBoard ? ownBoard ?? openSharedBoard!() : null;
        using var ownedGpu = options.UseGpu && sharedGpu is null ? AmdGpuSensors.Open(trackHistory: true) : null;
        using var tracking = options.UseGpu ? sharedGpu?.Track() : null;
        var gpu = options.UseGpu ? sharedGpu ?? ownedGpu : null;
        var readCpuTemp = board?.OpenCpuTemperature();
        var readFan = board?.OpenCpuFanRpm();
        var cpu = new CpuDisplayMetrics();
        var lastCpuTimes = CpuDisplayMetrics.ReadTimes();

        started();
        for (int sent = 0; options.Count is not int limit || sent < limit; sent++)
        {
            if (cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(2)))
                break;

            var times = CpuDisplayMetrics.ReadTimes();
            int load = CpuDisplayMetrics.CpuLoad(lastCpuTimes, times) ??
                throw new InvalidOperationException("Windows did not provide a fresh CPU load reading.");
            lastCpuTimes = times;
            var snapshot = options.UseHwinfo ? HwinfoSensors.Read() : null;
            var gpuReading = gpu?.Read().SingleOrDefault(reading =>
                reading.Name.Contains("RX 7800 XT", StringComparison.OrdinalIgnoreCase));
            double? temperature = options.UseGpu ? gpuReading?.EdgeCelsius :
                snapshot?.CpuTemperature ?? readCpuTemp?.Invoke();
            double? rpm = options.UseGpu ? gpuReading?.FanRpm :
                snapshot?.Fans.SingleOrDefault(fan => fan.Label == "CPU")?.Rpm ?? readFan?.Invoke();
            string fan = options.UseGpu ? "GPU fan" : "CPU Fan";
            var frame = new DisplayFrame(load, cpu.ReadClock(), options.UseGpu,
                DisplayFrame.RoundReading(temperature, 125, "temperature"), DisplayFrame.RoundReading(rpm, 9999, fan + " RPM"));
            display.Write(frame, cancellation);
            report(frame);
        }
    }

    internal static string FormatFrame(DisplayFrame frame)
    {
        string source = frame.GpuTemperature ? "GPU edge" : "CPU package";
        string fan = frame.GpuTemperature ? "GPU fan" : "CPU Fan";
        return $"{source} {frame.Celsius} °C, CPU {frame.CpuLoad}% at {frame.CpuMhz} MHz, {fan} {frame.FanRpm} RPM";
    }

    internal static void Stream(DisplayProgram program, Func<MotherboardFans> openBoard, Func<AmdGpuSensors> openGpu,
        Action started, Action<DisplayLayout, DisplayFrame> report, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var display = WindowsAioDisplay.Open();
        var board = program.NeedsBoard ? openBoard() : null;
        Func<float?>? readCpu = program.First.Temperature == DisplayTemperature.Cpu ||
            program.Alternate?.Temperature == DisplayTemperature.Cpu ? board!.OpenCpuTemperature() : null;
        var gpu = program.NeedsGpu ? openGpu() : null;
        using var tracking = gpu?.Track();
        var cpu = new CpuDisplayMetrics();
        var lastCpuTimes = CpuDisplayMetrics.ReadTimes();
        started();
        long start = 0;
        while (!cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(2)))
        {
            var layout = start == 0 ? program.First : program.At(Stopwatch.GetElapsedTime(start));
            var times = CpuDisplayMetrics.ReadTimes();
            int load = CpuDisplayMetrics.CpuLoad(lastCpuTimes, times) ??
                throw new InvalidOperationException("Windows did not provide a fresh CPU load reading.");
            lastCpuTimes = times;
            var gpuReading = layout.NeedsGpu ? gpu?.Read().SingleOrDefault(reading =>
                reading.Name.Contains("RX 7800 XT", StringComparison.OrdinalIgnoreCase)) : null;
            var frame = layout.CreateFrame(load, cpu.ReadClock(),
                layout.Temperature == DisplayTemperature.Cpu ? readCpu?.Invoke() : null, gpuReading,
                layout.Tachometer != DisplayTachometer.Gpu ? board!.ReadHeaders() : []);
            display.Write(frame, cancellation);
            if (start == 0)
                start = Stopwatch.GetTimestamp();
            report(layout, frame);
        }
    }
}
