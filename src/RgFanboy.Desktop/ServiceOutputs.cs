using System.Diagnostics;
using RGfanboy.Discovery;

namespace RGfanboy_Desktop;

internal static class ServiceOutputs
{
    private const int HandoverPollMilliseconds = 250;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);

    internal static void Run(CancellationToken stop)
    {
        WindowsOutputService.EnsureProtectedRoot();
        var gpu = new Lazy<AmdGpuSensors>(() => AmdGpuSensors.Open(trackHistory: false));
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (!WindowsOutputService.DesktopRequested())
                {
                    using var hardware = WindowsOutputService.TryTakeServiceControl();
                    if (hardware is not null && !WindowsOutputService.DesktopRequested() && !stop.IsCancellationRequested)
                        HoldHardware(gpu, stop);
                }
                stop.WaitHandle.WaitOne(HandoverPollMilliseconds);
            }
        }
        finally
        {
            if (gpu.IsValueCreated)
                gpu.Value.Dispose();
        }
    }

    private static void HoldHardware(Lazy<AmdGpuSensors> gpu, CancellationToken stop)
    {
        using var monitor = new DesktopMonitor(directBoard: true);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var token = session.Token;
        Task[] outputs = [];
        try
        {
            var settings = WindowsOutputService.Load();
            var workers = new List<Task>(3);
            if (settings.AppliedLighting.Count != 0)
                workers.Add(Task.Run(() => RunOutput("Lighting", () => PlayLighting(settings, token), token, retry: true)));
            if (settings is { ResumeDisplay: true, Display: { } display })
                workers.Add(Task.Run(() => RunOutput("AIO display", () => DisplayCommands.Stream(display,
                    monitor.OpenBoard, () => gpu.Value, () => { }, (_, _) => { }, token), token, retry: true)));
            if (settings.Cooling is { } cooling)
                workers.Add(Task.Run(() => RunOutput("Cooling", () => RunCooling(cooling, monitor, gpu, token), token, retry: false)));
            outputs = workers.ToArray();

            while (!token.WaitHandle.WaitOne(HandoverPollMilliseconds) && !WindowsOutputService.DesktopRequested())
            {
            }
        }
        finally
        {
            // A desktop request and an SCM stop both release the same output handles in order.
            session.Cancel();
            Task.WhenAll(outputs).GetAwaiter().GetResult();
        }
    }

    private static void RunOutput(string area, Action run, CancellationToken token, bool retry)
    {
        string? lastError = null;
        while (!token.IsCancellationRequested)
        {
            try
            {
                run();
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                if (error.Message != lastError)
                    WindowsOutputService.LogError(area, error);
                lastError = error.Message;
                if (!retry || token.WaitHandle.WaitOne(RetryDelay))
                    return;
            }
        }
    }

    private static void PlayLighting(DesktopPreferences settings, CancellationToken token)
    {
        var playback = new LightingPlayback();
        playback.Set(settings.AppliedLighting.Select(pair => (pair.Key, pair.Value)).ToArray(), TimeSpan.Zero);
        token.ThrowIfCancellationRequested();
        using var writer = WindowsMsiLighting.OpenWriter();
        var clock = Stopwatch.StartNew();
        do
        {
            token.ThrowIfCancellationRequested();
            var frame = playback.Frame(clock.Elapsed);
            if (frame.Length != 0 && writer.TryWriteFrame(frame.Select(entry => entry.Output).ToArray()))
                playback.Confirm(frame);
        } while (playback.HasWork && !token.WaitHandle.WaitOne(125));
    }

    private static void RunCooling(SavedCooling saved, DesktopMonitor monitor, Lazy<AmdGpuSensors> gpu, CancellationToken token)
    {
        var preset = CoolingPreset.All.FirstOrDefault(item => item.Name == saved.Preset);
        FanCommands.Execute(preset?.Cpu ?? FanCurve.Create(saved.Points), null, 0, null, _ => { }, token,
            monitor.OpenBoard, preset is null ? null : () => preset.GpuDemand(ReadGpuTemperature(gpu)));
    }

    private static double? ReadGpuTemperature(Lazy<AmdGpuSensors> gpu)
    {
        try
        {
            return gpu.Value.Read().FirstOrDefault(reading =>
                reading.Name.Contains("RX 7800 XT", StringComparison.OrdinalIgnoreCase))?.EdgeCelsius;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}
