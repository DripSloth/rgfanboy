using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RGfanboy.Discovery;

const string usage = """
    Usage: RGfanboy.Discovery usb
           RGfanboy.Discovery sensors [--hwinfo] [--watch [--count N]]
           RGfanboy.Discovery fans list
           RGfanboy.Discovery fans set ez-conn <duty-percent> --seconds <3–30>
           RGfanboy.Discovery fans curve check <file.json>
           RGfanboy.Discovery fans curve ez-conn <file.json> [--count N]
           RGfanboy.Discovery rgb list
           RGfanboy.Discovery rgb set <JAF|"JARGB 1"|"JARGB 2"|"JARGB 3"> <RRGGBB>
           RGfanboy.Discovery display info
           RGfanboy.Discovery display watch [--gpu|--hwinfo] [--count N]
    """;

if (args.Length == 0 || args is ["-h" or "--help"])
{
    Console.WriteLine(usage);
    Console.WriteLine("  usb      List present USB devices and their Windows driver services.");
    Console.WriteLine("  sensors  Read temperature, usage and fan RPM from the installed AMD graphics driver.");
    Console.WriteLine("  --hwinfo Include the target CPU temperature and motherboard RPM from HWiNFO shared memory.");
    Console.WriteLine("  --watch  Print a sample every two seconds. Press Ctrl+C to stop.");
    Console.WriteLine("  --count  Stop watch mode after N samples.");
    return 0;
}

bool usb = args is ["usb"];
var sensorOptions = SensorRunOptions.Parse(args);
var fanOptions = FanCommandOptions.Parse(args);
var rgbOptions = RgbCommandOptions.Parse(args);
var displayOptions = DisplayOptions.Parse(args);
if (!usb && sensorOptions is null && fanOptions is null && rgbOptions is null && displayOptions is null)
{
    Console.Error.WriteLine(usage);
    return 2;
}

if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ||
    RuntimeInformation.ProcessArchitecture != Architecture.X64)
{
    Console.Error.WriteLine("Discovery requires Windows 11 and an x64 .NET process.");
    return 1;
}

try
{
    if (usb)
    {
        var devices = WindowsUsb.Read();
        Console.WriteLine("Present USB devices (Plug and Play metadata)");
        Console.WriteLine($"{"Hardware ID",-38} {"Service",-15} Description");
        foreach (var device in devices)
            Console.WriteLine($"{device.HardwareId,-38} {device.Service,-15} {device.Description}");

        if (devices.Count == 0)
            Console.WriteLine("No present USB devices with vendor and product IDs were found.");
        return 0;
    }

    if (rgbOptions is not null)
        return RgbCommands.Run(rgbOptions);

    if (displayOptions is not null)
        return DisplayCommands.Run(displayOptions);

    return fanOptions is not null ? FanCommands.Run(fanOptions) : RunSensors(sensorOptions!);
}
catch (DllNotFoundException) when (sensorOptions is not null)
{
    Console.Error.WriteLine("The AMD ADLX library is unavailable in Windows System32.");
    return 1;
}
catch (EntryPointNotFoundException) when (sensorOptions is not null)
{
    Console.Error.WriteLine("The installed AMD graphics driver does not expose the required ADLX API.");
    return 1;
}
catch (FileNotFoundException) when (sensorOptions?.IncludeBoard == true)
{
    Console.Error.WriteLine("HWiNFO shared memory is unavailable. Open HWiNFO Sensors and enable Shared Memory Support.");
    return 1;
}
catch (UnauthorizedAccessException) when (sensorOptions?.IncludeBoard == true)
{
    Console.Error.WriteLine("Access to HWiNFO shared memory was denied. Run the CLI in the same Windows session with access to the export.");
    return 1;
}
catch (InvalidDataException error) when (sensorOptions?.IncludeBoard == true)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
catch (Exception error) when (fanOptions?.CurvePath is not null &&
    error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
catch (InvalidOperationException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

[SupportedOSPlatform("windows")]
static int RunSensors(SensorRunOptions options)
{
    bool cancelled = false;
    ConsoleCancelEventHandler requestStop = (_, keyboardEvent) =>
    {
        keyboardEvent.Cancel = true;
        Volatile.Write(ref cancelled, true);
    };

    if (options.Watch)
        Console.CancelKeyPress += requestStop;

    try
    {
        using var sensors = AmdGpuSensors.Open(options.Watch);
        Console.WriteLine("AMD GPU sensors (ADLX)");
        bool hasReadings = false;
        bool hasBoardReadings = false;

        for (int sample = 0; options.SampleCount is not int limit || sample < limit; sample++)
        {
            if (options.Watch)
            {
                // Give ADLX time to collect the first sample and space subsequent reads.
                Thread.Sleep(TimeSpan.FromSeconds(2));
                if (Volatile.Read(ref cancelled))
                    return 0;

                Console.WriteLine($"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}]");
            }

            var readings = sensors.Read();
            foreach (var reading in readings)
                Console.WriteLine(reading);

            bool hasSample = readings.Any(reading => reading.HasValue);
            if (options.Watch && !hasSample)
                Console.WriteLine("No GPU sensor sample available.");

            hasReadings |= hasSample;
            if (options.IncludeBoard)
                hasBoardReadings |= PrintBoardReadings(HwinfoSensors.Read());
        }

        if (!hasReadings)
            Console.Error.WriteLine("The AMD graphics driver returned no readable GPU sensors.");

        if (options.IncludeBoard && !hasBoardReadings)
            Console.Error.WriteLine("HWiNFO did not provide both the target CPU temperature and a motherboard fan reading.");

        return hasReadings && (!options.IncludeBoard || hasBoardReadings) ? 0 : 1;
    }
    finally
    {
        if (options.Watch)
            Console.CancelKeyPress -= requestStop;
    }
}

static bool PrintBoardReadings(BoardSnapshot snapshot)
{
    Console.WriteLine($"CPU and motherboard sensors (HWiNFO, sample {snapshot.SampledAt.ToLocalTime():HH:mm:ss zzz})");
    string temperature = snapshot.CpuTemperature is double celsius
        ? FormattableString.Invariant($"{celsius:0.##} °C")
        : "unavailable";
    Console.WriteLine($"CPU (Tctl/Tdie): {temperature}");

    if (snapshot.Fans.Count == 0)
        Console.WriteLine("Motherboard fan RPM: unavailable");

    foreach (var fan in snapshot.Fans)
        Console.WriteLine(FormattableString.Invariant($"{fan.Label}: {fan.Rpm:0.#} RPM"));

    return snapshot.CpuTemperature.HasValue && snapshot.Fans.Count != 0;
}
