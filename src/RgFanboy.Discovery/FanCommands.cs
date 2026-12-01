using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace RgFanboy.Discovery;

[SupportedOSPlatform("windows")]
internal static class FanCommands
{
    internal static int Run(FanCommandOptions options)
    {
        var curve = options.CurvePath is string path ? FanCurve.Load(path) : null;
        if (options.CheckCurve)
        {
            Console.WriteLine($"Valid fan curve with {curve!.PointCount} points.");
            return 0;
        }

        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("Run motherboard fan commands from an elevated terminal.");

        using var session = new Mutex(false, @"Global\RgFanboy.Ms7E62.Fans");
        try
        {
            if (!session.WaitOne(0))
                throw new InvalidOperationException("Another RgFanboy motherboard fan session is active.");
        }
        catch (AbandonedMutexException)
        {
            session.ReleaseMutex();
            throw new InvalidOperationException("A previous fan session ended unexpectedly. Check the fan settings in the BIOS before retrying.");
        }

        try
        {
            if (options.Duty is null && curve is null)
            {
                using var readOnlyBoard = MotherboardFans.Open();
                readOnlyBoard.List();
                return 0;
            }

            CheckForOtherFanTools();
            using var board = MotherboardFans.Open(includeCpu: curve is not null);
            var channel = board.OpenEzConnect();
            return curve is null
                ? Hold(channel, options.Duty!.Value, options.Seconds)
                : RunCurve(curve, channel, board.OpenCpuTemperature(), options.CurveCount);
        }
        finally
        {
            session.ReleaseMutex();
        }
    }

    private static int Hold(IManualFanChannel channel, int duty, int seconds)
    {
        return RunUntilCancelled(wait =>
        {
            var result = ManualFanHold.Run(channel, duty, TimeSpan.FromSeconds(seconds), wait, Thread.Sleep);
            Console.WriteLine($"EZ-Connect before: {result.Before}");
            Console.WriteLine($"EZ-Connect at manual duty: {result.During}");
            Console.WriteLine($"EZ-Connect after restore: {result.After}");
        }, "EZ-Connect hold cancelled. Original duty restored and checked.");
    }

    private static int RunCurve(FanCurve curve, IManualFanChannel channel, Func<float?> readTemperature, int? count)
    {
        return RunUntilCancelled(wait =>
        {
            var restored = FanCurveSession.Run(curve, channel, readTemperature, count, wait, Thread.Sleep, observation =>
            {
                string mode = observation.Override is int duty ? $"override {duty}%" : "BIOS";
                if (observation.Emergency)
                    mode += ", thermal threshold";

                Console.WriteLine(FormattableString.Invariant(
                    $"CPU {observation.Celsius:0.##} °C, curve demand {observation.Demand}%, {mode}, EZ-Connect {observation.Fan}"));
            });

            if (restored is FanSample sample)
                Console.WriteLine($"EZ-Connect after restore: {sample}");
        }, "EZ-Connect curve stopped.");
    }

    private static int RunUntilCancelled(Action<Action<TimeSpan>> run, string cancellationMessage)
    {
        bool cancelled = false;
        ConsoleCancelEventHandler stop = (_, keyboardEvent) =>
        {
            keyboardEvent.Cancel = true;
            Volatile.Write(ref cancelled, true);
        };

        Console.CancelKeyPress += stop;
        try
        {
            run(WaitForHold);
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine(cancellationMessage);
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= stop;
        }

        void WaitForHold(TimeSpan duration)
        {
            var elapsed = Stopwatch.StartNew();
            while (!Volatile.Read(ref cancelled) && elapsed.Elapsed < duration)
                Thread.Sleep(50);

            if (Volatile.Read(ref cancelled))
                throw new OperationCanceledException();
        }
    }

    private static void CheckForOtherFanTools()
    {
        foreach (string name in new[] { "HWiNFO64", "FanControl", "LibreHardwareMonitor", "WTools", "MSI.CentralServer" })
        {
            Process[] processes = Process.GetProcessesByName(name);
            try
            {
                if (processes.Length != 0)
                    throw new InvalidOperationException($"Close {name} before applying a motherboard fan override.");
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }
        }
    }
}
