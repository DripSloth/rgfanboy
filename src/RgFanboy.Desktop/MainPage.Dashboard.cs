using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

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
        int columns = args.NewSize.Width >= 570 ? 3 : args.NewSize.Width >= 370 ? 2 : 1;
        if (MetricGrid.ColumnDefinitions.Count != columns)
        {
            ArrangeGrid(MetricGrid, columns);
            Grid.SetColumnSpan(FanCard, columns == 2 ? 2 : 1);
        }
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
        if (latest is null)
            return;

        var sample = latest.Sample;
        HomeCpuUsage.Text = $"Usage {DashboardReadings.Format(sample.CpuUsage, "%", age)}";
        HomeGpuUsage.Text = $"Usage {DashboardReadings.Format(sample.Gpu?.UsagePercent, "%", age)}";
        CpuValue.Text = DashboardReadings.Format(sample.CpuCelsius, "°C", age);
        GpuValue.Text = DashboardReadings.Format(sample.Gpu?.EdgeCelsius, "°C", age);
        HotspotValue.Text = $"Hotspot {DashboardReadings.Format(sample.Gpu?.HotspotCelsius, "°C", age)}";
        CaseFanValue.Text = DashboardReadings.Format(sample.CaseFan?.Rpm, "RPM", age);
        CpuFanValue.Text = $"CPU fan {DashboardReadings.Format(sample.CpuFanRpm, "RPM", age)}";
        MonitorSourceText.Text = $"{sample.GpuError ?? sample.Gpu?.Name ?? "GPU unavailable"} · {sample.BoardSource}";
        SampleTime.Text = $"Last updated {latest.LocalTime:HH:mm:ss}" + (age >= DashboardReadings.StaleAfter ? " · stale" : "");
        if (chartSamples.LastOrDefault() != latest)
        {
            lock (historyGate)
                chartSamples = history.ToArray();
            DrawHistory();
        }
    }

    private void TrendResized(object sender, SizeChangedEventArgs args) => DrawHistory();

    private void DrawHistory()
    {
        if (!renderMonitor || MonitorView?.Visibility != Visibility.Visible)
            return;
        double width = TrendSurface.ActualWidth;
        double height = TrendSurface.ActualHeight;
        double[] temperatures = chartSamples
            .SelectMany(sample => new[] { sample.Sample.CpuCelsius, sample.Sample.Gpu?.EdgeCelsius })
            .OfType<double>().Where(double.IsFinite).ToArray();
        double minimum = temperatures.Length > 0 ? Math.Max(0, Math.Floor((temperatures.Min() - 5) / 10) * 10) : 0;
        double maximum = temperatures.Length > 0 ? Math.Max(minimum + 20, Math.Ceiling((temperatures.Max() + 5) / 10) * 10) : 100;
        TopTemperature.Text = $"{maximum:0} °C";
        MidTemperature.Text = $"{(maximum + minimum) / 2:0} °C";
        BottomTemperature.Text = $"{minimum:0} °C";
        CpuLine.Data = Plot(sample => sample.CpuCelsius);
        GpuLine.Data = Plot(sample => sample.Gpu?.EdgeCelsius);
        TrendEmpty.Visibility = temperatures.Length > 0 ? Visibility.Collapsed : Visibility.Visible;

        PathGeometry Plot(Func<MonitorSample, double?> select)
        {
            var geometry = new PathGeometry();
            if (chartSamples.Length == 0)
                return geometry;

            long start = chartSamples[0].Timestamp;
            double span = Math.Max(2, Stopwatch.GetElapsedTime(start, chartSamples[^1].Timestamp).TotalSeconds);
            PathFigure? series = null;
            long previous = start;
            foreach (var entry in chartSamples)
            {
                if (Stopwatch.GetElapsedTime(previous, entry.Timestamp) >= DashboardReadings.StaleAfter)
                    series = null;
                previous = entry.Timestamp;
                if (select(entry.Sample) is not double value || !double.IsFinite(value))
                {
                    series = null;
                    continue;
                }
                var point = new Point(width * Stopwatch.GetElapsedTime(start, entry.Timestamp).TotalSeconds / span,
                    height * (1 - (Math.Clamp(value, minimum, maximum) - minimum) / (maximum - minimum)));
                if (series is null)
                {
                    series = new PathFigure { StartPoint = point };
                    // A short stroke also shows isolated readings on either side of a gap.
                    series.Segments.Add(new LineSegment { Point = new Point(point.X + (point.X >= width - 2 ? -2 : 2), point.Y) });
                    geometry.Figures.Add(series);
                }
                else
                    series.Segments.Add(new LineSegment { Point = point });
            }
            return geometry;
        }
    }
}
