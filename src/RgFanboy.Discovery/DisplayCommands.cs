using System.ComponentModel;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace RgFanboy.Discovery;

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
        if (!options.UseHwinfo && !options.UseGpu)
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                throw new InvalidOperationException("Direct motherboard telemetry requires an elevated terminal and PawnIO. Use --hwinfo for the shared memory backend.");
        }

        using var cancelled = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, request) =>
        {
            request.Cancel = true;
            cancelled.Cancel();
        };
        Console.CancelKeyPress += stop;
        try
        {
            using var display = WindowsAioDisplay.Open();
            using var board = options.UseHwinfo || options.UseGpu ? null : MotherboardFans.Open(includeCpu: true);
            using var gpu = options.UseGpu ? AmdGpuSensors.Open(trackHistory: true) : null;
            var readCpuTemp = board?.OpenCpuTemperature();
            var readFan = board?.OpenCpuFanRpm();
            var cpu = new CpuDisplayMetrics();
            var lastCpuTimes = CpuDisplayMetrics.ReadTimes();

            Console.WriteLine("Cooler Master display telemetry. Press Ctrl+C to stop.");
            for (int sent = 0; options.Count is not int limit || sent < limit; sent++)
            {
                if (cancelled.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(2)))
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
                    RoundReading(temperature, 125, "temperature"), RoundReading(rpm, 9999, fan + " RPM"));
                display.Write(frame, cancelled.Token);
                string source = options.UseGpu ? "GPU edge" : "CPU package";
                Console.WriteLine($"{source} {frame.Celsius} °C, CPU {frame.CpuLoad}% at {frame.CpuMhz} MHz, {fan} {frame.FanRpm} RPM");
            }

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

    private static int RoundReading(double? value, int max, string label)
    {
        if (value is not double reading || !double.IsFinite(reading) || reading < 0 || reading > max)
            throw new InvalidOperationException($"The {label} reading is unavailable or out of range.");
        return (int)Math.Round(reading);
    }
}
