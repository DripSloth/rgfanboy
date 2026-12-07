using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private sealed record TimedSample(MonitorSample Sample, DateTime LocalTime, long Timestamp);
    private const int HistoryLimit = 60;
    private readonly object historyGate = new();
    private readonly List<TimedSample> history = new(HistoryLimit);
    private TimedSample[] chartSamples = [];
    private readonly DispatcherQueueTimer readoutTimer;
    private int monitorRefreshPending;
    private volatile bool renderMonitor = true;
    private string displayOutputStatus = "Idle";
    private TelemetryGauge cpuGauge = null!;
    private TelemetryGauge gpuGauge = null!;
    private static readonly SolidColorBrush WaitingLamp = new(Color.FromArgb(255, 120, 133, 152));
    private static readonly SolidColorBrush ConnectedLamp = new(Color.FromArgb(255, 30, 158, 102));
    private static readonly SolidColorBrush LimitedLamp = new(Color.FromArgb(255, 208, 137, 36));
    private static readonly SolidColorBrush OfflineLamp = new(Color.FromArgb(255, 218, 77, 82));

    private void InitialiseDashboard()
    {
        cpuGauge = new(CpuGaugeHost, "CPU package temperature", 100, CpuGaugeTrack);
        gpuGauge = new(GpuGaugeHost, "GPU edge temperature", 120, GpuGaugeTrack);
        DrawHistory();
    }

    private void HomeHeadingResized(object sender, SizeChangedEventArgs args)
    {
        if (HomeOptions is null)
            return;
        bool narrow = args.NewSize.Width < 520;
        Grid.SetColumn(HomeOptions, narrow ? 0 : 1);
        Grid.SetRow(HomeOptions, narrow ? 1 : 0);
        Grid.SetColumnSpan(HomeOptions, narrow ? 2 : 1);
    }

    private void MetricGridResized(object sender, SizeChangedEventArgs args)
    {
        int columns = args.NewSize.Width >= 690 ? 3 : args.NewSize.Width >= 380 ? 2 : 1;
        if (MetricGrid.ColumnDefinitions.Count != columns)
        {
            ArrangeGrid(MetricGrid, columns);
            Grid.SetColumnSpan(ClockCard, columns == 2 ? 2 : 1);
        }
    }

    private void HistoryGridResized(object sender, SizeChangedEventArgs args)
    {
        int columns = args.NewSize.Width >= 540 ? 2 : 1;
        if (HistoryGrid.ColumnDefinitions.Count != columns)
            ArrangeGrid(HistoryGrid, columns);
    }

    private void HomeOutputGridResized(object sender, SizeChangedEventArgs args)
    {
        int columns = args.NewSize.Width >= 450 ? 3 : 1;
        if (HomeOutputGrid.ColumnDefinitions.Count != columns)
            ArrangeGrid(HomeOutputGrid, columns);
    }

    private void RefreshHomeOutputs()
    {
        if (!windowVisible || MonitorView?.Visibility != Visibility.Visible || HomeCoolingStatus is null)
            return;
        HomeCoolingStatus.Text = hardwareInitialised ? coolingStatus : "Waiting for desktop control";
        HomeLightingStatus.Text = LightingOverview();
        HomeDisplayStatus.Text = sendingDisplay && sentFrame is { } sent &&
            Stopwatch.GetElapsedTime(sent.Timestamp) >= DashboardReadings.StaleAfter
            ? $"{displayOutputStatus} · last frame stale" : displayOutputStatus;
    }

    private void RecordSample(MonitorSample sample)
    {
        lock (historyGate)
        {
            if (history.Count == HistoryLimit)
                history.RemoveAt(0);
            history.Add(new(sample, DateTime.Now, Stopwatch.GetTimestamp()));
        }
        QueueMonitorRefresh();
    }

    private void UpdateMonitorVisibility()
    {
        renderMonitor = windowVisible && (MonitorView.Visibility == Visibility.Visible ||
            CoolingView?.Visibility == Visibility.Visible || DisplayView?.Visibility == Visibility.Visible);
        if (renderMonitor && !readoutTimer.IsRunning)
            readoutTimer.Start();
        else if (!renderMonitor)
            readoutTimer.Stop();
        QueueMonitorRefresh();
    }

    private void QueueMonitorRefresh()
    {
        if (!renderMonitor || Interlocked.Exchange(ref monitorRefreshPending, 1) != 0)
            return;
        if (!DispatcherQueue.TryEnqueue(RefreshMonitor))
            Interlocked.Exchange(ref monitorRefreshPending, 0);
    }

    private void RefreshMonitor()
    {
        Interlocked.Exchange(ref monitorRefreshPending, 0);
        if (!renderMonitor)
            return;

        TimedSample? latest;
        lock (historyGate)
            latest = history.LastOrDefault();

        var age = latest is null ? TimeSpan.Zero : Stopwatch.GetElapsedTime(latest.Timestamp);
        if (CoolingView?.Visibility == Visibility.Visible)
        {
            if (latest is not null)
                RefreshCoolingTelemetry(latest.Sample, latest.LocalTime, latest.Timestamp);
            else
                RefreshCoolingReadout(null, 0, age);
            return;
        }

        if (DisplayView?.Visibility == Visibility.Visible)
        {
            RenderDisplayPreview(latest?.Sample, age);
            return;
        }

        RefreshHomeOutputs();
        RefreshConnections(latest?.Sample, age);
        if (latest is null)
            return;

        var sample = latest.Sample;
        HomeCpuUsage.Text = $"Usage {DashboardReadings.Format(sample.CpuUsage, "%", age)}";
        HomeGpuUsage.Text = $"Usage {DashboardReadings.Format(sample.Gpu?.UsagePercent, "%", age)}";
        cpuGauge.Update(sample.CpuCelsius, age);
        gpuGauge.Update(sample.Gpu?.EdgeCelsius, age);
        HotspotValue.Text = $"Hotspot {DashboardReadings.Format(sample.Gpu?.HotspotCelsius, "°C", age)}";
        CpuFanValue.Text = $"CPU fan {DashboardReadings.Format(sample.CpuFanRpm, "RPM", age)}";
        ClockValue.Text = DashboardReadings.Format(sample.CpuClockMhz, "MHz", age);
        var fan = sample.CaseFan;
        HomeFanValue.Text = $"{DashboardReadings.Format(fan?.Rpm, "RPM", age)} · Duty {DashboardReadings.Format(fan?.Duty, "%", age)}";
        MonitorSourceText.Text = $"{sample.GpuError ?? sample.Gpu?.Name ?? "GPU unavailable"} · {sample.BoardSource}";
        SampleTime.Text = $"Last updated {latest.LocalTime:HH:mm:ss}" + (age >= DashboardReadings.StaleAfter ? " · stale" : "");
        if (chartSamples.LastOrDefault() != latest)
        {
            lock (historyGate)
                chartSamples = history.ToArray();
            DrawHistory();
        }
    }

    private void RefreshConnections(MonitorSample? sample, TimeSpan age)
    {
        string headline, detail;
        SolidColorBrush lamp;
        if (sample is null)
            (headline, detail, lamp) = ("Waiting for device readings", "", WaitingLamp);
        else if (age >= DashboardReadings.StaleAfter)
            (headline, detail, lamp) = ("Device status is stale", "Resume monitoring or sample once to check again.", LimitedLamp);
        else
        {
            bool motherboard = DashboardReadings.IsReading(sample.CpuCelsius) || sample.Fans.Any(fan =>
                DashboardReadings.IsReading(fan.Sample.Rpm) || DashboardReadings.IsReading(fan.Sample.Duty));
            bool gpuOnline = sample.GpuError is null && sample.Gpu?.HasValue == true;
            bool? lighting = sample.Usb?.Lighting;
            bool? display = sample.Usb?.Display;
            int count = (motherboard ? 1 : 0) + (gpuOnline ? 1 : 0) + (lighting == true ? 1 : 0) + (display == true ? 1 : 0);
            (headline, lamp) = count switch
            {
                4 => ("All devices detected", ConnectedLamp),
                0 when sample.Usb is not null => ("No devices responding", OfflineLamp),
                _ => ($"{count} of 4 devices detected", LimitedLamp)
            };
            detail = $"Motherboard: {(motherboard ? "Live" : "Unavailable")}   ·   GPU: {(gpuOnline ? "Live" : "Unavailable")}   ·   " +
                $"Lighting USB: {UsbStatus(lighting)}   ·   AIO USB: {UsbStatus(display)}";
        }
        if (ConnectionHeadline.Text != headline)
            ConnectionHeadline.Text = headline;
        if (ConnectionDetail.Text != detail)
            ConnectionDetail.Text = detail;
        if (ConnectionLamp.Fill != lamp)
            ConnectionLamp.Fill = lamp;

        static string UsbStatus(bool? connected) => connected switch { true => "Detected", false => "Missing", _ => "Unknown" };
    }

    private void DrawHistory()
    {
        long latest = chartSamples.LastOrDefault()?.Timestamp ?? 0;
        var window = chartSamples
            .Select(entry => (Age: Stopwatch.GetElapsedTime(entry.Timestamp, latest), entry.Sample))
            .Where(entry => entry.Age <= TelemetryChart.Duration)
            .ToArray();
        var temperatures = window.Select(entry => new TelemetryChart.Sample(
            entry.Age, entry.Sample.CpuCelsius, entry.Sample.Gpu?.EdgeCelsius)).ToArray();
        var clock = window.Select(entry => new TelemetryChart.Sample(entry.Age, entry.Sample.CpuClockMhz)).ToArray();
        var fan = window.Select(entry => new TelemetryChart.Sample(entry.Age, entry.Sample.CaseFan?.Rpm)).ToArray();

        var validTemperatures = temperatures
            .SelectMany(point => new[] { point.Primary, point.Secondary })
            .OfType<double>().Where(double.IsFinite).ToArray();
        double low = 0, high = 100;
        if (validTemperatures.Length > 0)
        {
            low = Math.Max(0, Math.Floor((validTemperatures.Min() - 5) / 10) * 10);
            high = Math.Max(low + 20, Math.Ceiling((validTemperatures.Max() + 5) / 10) * 10);
        }

        string emptyMessage = window.Length == 0 ? "Waiting for readings" : "No readings in this interval";
        TemperatureChart.Update(temperatures, low, high, false, emptyMessage);
        ClockChart.Update(clock, 0, Ceiling(clock, 1000, 4000), true, emptyMessage);
        FanChart.Update(fan, 0, Ceiling(fan, 500, 1500), true, emptyMessage);

        static double Ceiling(TelemetryChart.Sample[] points, double step, double fallback)
        {
            double peak = points.Select(point => point.Primary).OfType<double>().Where(double.IsFinite).DefaultIfEmpty(0).Max();
            return Math.Max(fallback, Math.Ceiling(peak / step) * step);
        }
    }
}
