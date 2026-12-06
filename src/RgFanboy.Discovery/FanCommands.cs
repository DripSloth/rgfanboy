using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace RGfanboy.Discovery;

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

        using var cancelled = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, request) =>
        {
            request.Cancel = true;
            cancelled.Cancel();
        };
        Console.CancelKeyPress += stop;
        try
        {
            Execute(curve, options.Duty, options.Seconds, options.CurveCount, Console.WriteLine, cancelled.Token);
            return 0;
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
        {
            Console.WriteLine(curve is null
                ? "EZ-Connect command cancelled."
                : "EZ-Connect curve stopped.");
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= stop;
        }
    }

    internal static void Execute(FanCurve? curve, int? duty, int seconds, int? sampleCount,
        Action<string> report, CancellationToken cancellation, Func<MotherboardFans>? openSharedBoard = null,
        Func<int>? secondaryDemand = null, Action<FanOutputUpdate>? output = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("Motherboard fan commands require administrator access.");

        using var session = new Mutex(false, @"Global\RGfanboy.Ms7E62.Fans");
        try
        {
            if (!session.WaitOne(0))
                throw new InvalidOperationException("Another RGfanboy motherboard fan session is active.");
        }
        catch (AbandonedMutexException)
        {
            session.ReleaseMutex();
            throw new InvalidOperationException("A previous fan session ended unexpectedly. Check the fan settings in the BIOS before retrying.");
        }

        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (duty is null && curve is null)
            {
                using var ownReadOnlyBoard = openSharedBoard is null ? MotherboardFans.Open() : null;
                (ownReadOnlyBoard ?? openSharedBoard!()).List(report);
                return;
            }

            CheckForOtherFanTools();
            using var ownBoard = openSharedBoard is null ? MotherboardFans.Open(includeCpu: curve is not null) : null;
            var board = ownBoard ?? openSharedBoard!();
            var channel = board.OpenEzConnect();
            cancellation.ThrowIfCancellationRequested();

            if (curve is null)
            {
                var result = ManualFanHold.Run(channel, duty!.Value, TimeSpan.FromSeconds(seconds), Wait, Thread.Sleep, output);
                report($"EZ-Connect before: {result.Before}");
                report($"EZ-Connect at manual duty: {result.During}");
                report($"EZ-Connect after restore: {result.After}");
                return;
            }

            var restored = FanCurveSession.Run(curve, channel, board.OpenCpuTemperature(), sampleCount, Wait,
                Thread.Sleep, observation => report(FormatObservation(observation)), secondaryDemand, output);
            if (restored is FanSample sample)
                report($"EZ-Connect after restore: {sample}");
        }
        finally
        {
            session.ReleaseMutex();
        }

        void Wait(TimeSpan duration)
        {
            if (cancellation.WaitHandle.WaitOne(duration))
                cancellation.ThrowIfCancellationRequested();
        }
    }

    private static string FormatObservation(CurveObservation observation)
    {
        string mode = observation.Override is int duty ? $"override {duty}%" : "BIOS";
        if (observation.Emergency)
            mode += ", thermal threshold";

        return FormattableString.Invariant(
            $"CPU {observation.Celsius:0.##} °C, curve demand {observation.Demand}%, {mode}, EZ-Connect {observation.Fan}");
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
