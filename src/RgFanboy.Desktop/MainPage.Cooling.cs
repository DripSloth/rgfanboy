using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RGfanboy.Discovery;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private readonly List<(TextBlock Name, TextBlock Rpm, TextBlock Duty)> tachometerRows = [];
    private string coolingStatus = "BIOS in control";
    private FanOutputUpdate coolingOutput;
    private long coolingOutputTimestamp;
    private string? activeCurveName;
    private bool coolingRestored;

    private void CoolingLayoutResized(object sender, SizeChangedEventArgs args) =>
        ArrangeColumns(CoolingLayout, CoolingSummary, args.NewSize.Width, 730);

    private void CoolingMetricsResized(object sender, SizeChangedEventArgs args)
    {
        int columns = args.NewSize.Width >= 500 ? 4 : 2;
        if (CoolingMetrics.ColumnDefinitions.Count != columns)
            ArrangeGrid(CoolingMetrics, columns);
    }

    private void CoolingModeChanged(object sender, SelectionChangedEventArgs args) => UpdateCoolingControls();

    private void UpdateCoolingControls()
    {
        if (ApplyCoolingModeButton is null)
            return;

        ReadFansButton.IsEnabled = CanReadMonitor();
        CoolingMonitorButton.Content = liveMonitoring ? "Pause monitoring" : "Resume monitoring";
        CoolingMonitorButton.IsEnabled = StartMonitorButton.IsEnabled;
        int mode = Math.Max(0, CoolingMode.SelectedIndex);
        bool busy = operations.ContainsKey(HardwareArea.Cooling);
        ApplyCoolingModeButton.Content = mode == 0 ? "Return to BIOS" : $"Start {CoolingPreset.All[mode - 1].Name}";
        ApplyCoolingModeButton.IsEnabled = HardwareReady &&
            (mode == 0 ? CanStopArea(HardwareArea.Cooling) || preferences.Cooling is not null : HasMotherboardAccess && !busy);
        CoolingStop.IsEnabled = CanStopArea(HardwareArea.Cooling);
        UpdateCoolingStatus();
    }

    private bool CanReadMonitor() => monitorCancellation is null && HardwareReady;

    private async void ReadFansClicked(object sender, RoutedEventArgs args) => await ReadMonitor(live: false);

    private async void ApplyCoolingModeClicked(object sender, RoutedEventArgs args)
    {
        if (CoolingMode.SelectedIndex == 0)
        {
            StopCooling();
            return;
        }
        if (!HasMotherboardAccess)
            return;
        var preset = CoolingPreset.All[CoolingMode.SelectedIndex - 1];
        await StartCoolingCurve(preset.Cpu, preset);
    }

    private async Task StartCoolingCurve(FanCurve curve, CoolingPreset? preset)
    {
        if (!CanStart(HardwareArea.Cooling))
            return;
        bool remembered = false;
        string name = preset?.Name ?? "Custom";
        BeginCooling($"Starting {name.ToLowerInvariant()} curve…");
        activeCurveName = name;
        bool ended = await RunOperation(HardwareArea.Cooling, $"Running {name} cooling", token =>
            FanCommands.Execute(curve, null, 0, null, _ => { }, token, monitor.OpenBoard,
                preset is null ? null : () => preset.GpuDemand(ReadCoolingGpuTemperature()), update => Post(() =>
            {
                if (!remembered && update.Phase == FanOutputPhase.Curve && CanStopArea(HardwareArea.Cooling))
                {
                    remembered = true;
                    var points = curve.Points.ToArray();
                    if (preferences.Cooling is not { } saved || saved.Preset != preset?.Name || !saved.Points.SequenceEqual(points))
                        SavePreferences(current => current with { Cooling = new(preset?.Name, points) }, clearError: false);
                }
                ObserveCooling(update);
            })),
            $"Stopped {name} cooling", "Stopping cooling · restoring BIOS control");
        ShowCoolingEnd(ended);
    }

    private void StopCooling()
    {
        if (!closeWhenFinished && preferences.Cooling is not null)
            SavePreferences(current => current with { Cooling = null }, clearError: false);
        if (CanStopArea(HardwareArea.Cooling))
            coolingStatus = "Returning to BIOS…";
        Stop(HardwareArea.Cooling);
        UpdateCoolingControls();
    }

    private void BeginCooling(string status)
    {
        coolingOutput = default;
        coolingOutputTimestamp = 0;
        coolingRestored = false;
        coolingStatus = status;
    }

    private void ObserveCooling(FanOutputUpdate update)
    {
        coolingOutput = update;
        coolingOutputTimestamp = Stopwatch.GetTimestamp();
        if (update.Phase is FanOutputPhase.Boost or FanOutputPhase.Restoring || update.Override.HasValue)
            coolingRestored = false;
        if (update.Phase == FanOutputPhase.Restored)
            coolingRestored = true;

        coolingStatus = update.Phase switch
        {
            FanOutputPhase.Restored => "BIOS handoff confirmed",
            FanOutputPhase.Restoring => "Returning to BIOS · checking duty and RPM…",
            _ when !CanStopArea(HardwareArea.Cooling) => "Returning to BIOS…",
            FanOutputPhase.Boost => "Timed boost running",
            _ when update.Emergency && update.Override.HasValue => $"{activeCurveName} curve · thermal boost",
            _ when update.Override.HasValue => $"{activeCurveName} curve · RGfanboy boosting",
            _ => coolingRestored ? $"{activeCurveName} curve running · BIOS handoff confirmed"
                : $"{activeCurveName} curve running · BIOS duty"
        };
        UpdateCoolingStatus();
        QueueMonitorRefresh();
    }

    private void ShowCoolingEnd(bool completed)
    {
        activeCurveName = null;
        coolingOutput = coolingOutput with { Demand = null, Celsius = null };
        coolingStatus = coolingRestored ? "BIOS in control · handoff confirmed" :
            completed ? "BIOS in control" :
            coolingOutput.Phase == FanOutputPhase.Restoring ? "BIOS handoff could not be confirmed" :
            "Cooling ended on error · check status";
        UpdateCoolingStatus();
        QueueMonitorRefresh();
    }

    private void UpdateCoolingStatus()
    {
        if (FanReadings is not null && FanReadings.Text != coolingStatus)
            FanReadings.Text = coolingStatus;
        RefreshHomeOutputs();
    }

    private double? ReadCoolingGpuTemperature()
    {
        lock (historyGate)
        {
            if (history.Count > 0 && Stopwatch.GetElapsedTime(history[^1].Timestamp) < TimeSpan.FromSeconds(4) &&
                history[^1].Sample.Gpu is { EdgeCelsius: double value } gpuReading &&
                gpuReading.Name.Contains("RX 7800 XT", StringComparison.OrdinalIgnoreCase))
                return value;
        }

        try
        {
            return OpenGpu().Read().FirstOrDefault(reading =>
                reading.Name.Contains("RX 7800 XT", StringComparison.OrdinalIgnoreCase))?.EdgeCelsius;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private void RefreshCoolingTelemetry(MonitorSample sample, DateTime sampledAt, long timestamp)
    {
        TimeSpan age = Stopwatch.GetElapsedTime(timestamp);
        RefreshCoolingReadout(sample, timestamp, age);
        CoolingCpuTemp.Text = "CPU · " + DashboardReadings.Format(sample.CpuCelsius, "°C", age);
        CoolingGpuTemp.Text = "GPU · " + DashboardReadings.Format(sample.Gpu?.EdgeCelsius, "°C", age);
        CoolingCpuUsage.Text = "Usage " + DashboardReadings.Format(sample.CpuUsage, "%", age);
        CoolingGpuUsage.Text = "Usage " + DashboardReadings.Format(sample.Gpu?.UsagePercent, "%", age);
        CoolingSampleSource.Text = $"{sampledAt:HH:mm:ss} · {sample.BoardSource} · {sample.GpuError ?? sample.Gpu?.Name ?? "GPU unavailable"}";
        int count = sample.Fans.Length + 1;
        while (tachometerRows.Count < count)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(82) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(82) });
            var name = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var rpm = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
            var duty = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(rpm, 1);
            Grid.SetColumn(duty, 2);
            row.Children.Add(name);
            row.Children.Add(rpm);
            row.Children.Add(duty);
            tachometerRows.Add((name, rpm, duty));
            CoolingFanRows.Children.Add(row);
        }

        for (int index = 0; index < tachometerRows.Count; index++)
        {
            var (name, rpm, duty) = tachometerRows[index];
            CoolingFanRows.Children[index].Visibility = index < count ? Visibility.Visible : Visibility.Collapsed;
            if (index >= count)
                continue;
            if (index == sample.Fans.Length)
            {
                name.Text = "GPU fan";
                rpm.Text = DashboardReadings.Format(sample.Gpu?.FanRpm, "", age);
                duty.Text = "—";
                continue;
            }
            var fan = sample.Fans[index];
            name.Text = fan.Name;
            rpm.Text = DashboardReadings.Format(fan.Sample.Rpm, "", age);
            duty.Text = DashboardReadings.Format(fan.Sample.Duty, "%", age);
        }
    }

    private void RefreshCoolingReadout(MonitorSample? sample, long timestamp, TimeSpan age)
    {
        var outputAge = Stopwatch.GetElapsedTime(coolingOutputTimestamp);
        var useOutputFan = coolingOutput.Fan.HasValue &&
            (coolingOutputTimestamp >= timestamp || (sample?.CaseFan is null && outputAge < DashboardReadings.StaleAfter));
        var fan = useOutputFan ? coolingOutput.Fan : sample?.CaseFan;
        var fanAge = useOutputFan ? outputAge : age;
        var useCurveCpu = coolingOutput.Celsius.HasValue &&
            (coolingOutputTimestamp >= timestamp || (sample?.CpuCelsius is null && outputAge < DashboardReadings.StaleAfter));
        CurveCpuValue.Text = DashboardReadings.Format(useCurveCpu ? coolingOutput.Celsius : sample?.CpuCelsius,
            "°C", useCurveCpu ? outputAge : age);
        CurveDemandValue.Text = coolingOutput.Demand is int duty ? $"{duty}%" : "—";
        CurveMeasuredValue.Text = DashboardReadings.Format(fan?.Duty, "%", fanAge);
        CurveRpmValue.Text = DashboardReadings.Format(fan?.Rpm, "RPM", fanAge);
    }
    private async void BoostClicked(object sender, RoutedEventArgs args)
    {
        if (!CanStart(HardwareArea.Cooling))
            return;
        if (!IsWholeNumber(DutyInput.Value, 1, 100) || !IsWholeNumber(SecondsInput.Value, 3, 30))
        {
            ShowError("Invalid boost settings", "Enter an integer duty from 1–100% and a duration from 3–30 seconds.");
            return;
        }

        int duty = (int)DutyInput.Value;
        int seconds = (int)SecondsInput.Value;
        BeginCooling("Starting timed boost…");
        bool ended = await RunOperation(HardwareArea.Cooling, "Holding fan boost", token =>
            FanCommands.Execute(null, duty, seconds, null, _ => { }, token, monitor.OpenBoard,
                output: update => Post(() => ObserveCooling(update))),
            "Boost complete · BIOS duty restored", "Stopping boost · restoring BIOS control");
        ShowCoolingEnd(ended);
    }

}
