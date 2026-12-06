using System.Diagnostics;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RGfanboy.Discovery;
using Windows.UI;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private static readonly SolidColorBrush PanelLit = new(Colors.White);
    private static readonly SolidColorBrush PanelDim = new(Color.FromArgb(255, 50, 53, 63));
    private static readonly SolidColorBrush PanelAccent = new(Color.FromArgb(255, 176, 154, 255));
    private static readonly SolidColorBrush PanelWarm = new(Color.FromArgb(255, 255, 186, 82));
    private static readonly SolidColorBrush PanelLabel = new(Color.FromArgb(255, 187, 190, 205));
    private readonly List<Line> previewRing = [];
    private readonly List<Line> previewBar = [];
    private TextBlock? panelSource, panelUnit;
    private PanelDigits? panelTemperature, panelRpm, panelLoad, panelClock;
    private DisplayProgram? previewProgram;
    private long previewStart;
    private bool sendingDisplay;
    private (DisplayLayout Layout, DisplayFrame Frame, DateTime Time, long Timestamp)? sentFrame;

    private void SetDisplayStatus(string status, string? detail = null)
    {
        displayOutputStatus = status;
        if (DisplayStatus is not null)
            DisplayStatus.Text = detail ?? status;
        RefreshHomeOutputs();
    }

    private void RenderDisplayPreview(MonitorSample? sample, TimeSpan age)
    {
        if (DisplayPanel is null || changingDisplayLayout)
            return;

        var program = ReadDisplayProgram();
        if (program != previewProgram)
        {
            previewProgram = program;
            previewStart = Stopwatch.GetTimestamp();
        }
        var layout = program?.At(Stopwatch.GetElapsedTime(previewStart)) ?? SelectedLayout;
        bool stale = age >= DashboardReadings.StaleAfter;
        var current = stale ? null : sample;
        // The hardware stream uses the target discrete Radeon, so the same source is used here.
        var gpu = current?.Gpu is { } reading && reading.Name.Contains("RX 7800 XT", StringComparison.OrdinalIgnoreCase)
            ? reading : null;
        var values = DisplayPreviewReadings.FromLayout(layout, current?.CpuCelsius, current?.CpuUsage,
            current?.CpuClockMhz, gpu, current?.Fans ?? []);
        string state = stale ? "Preview · monitor readings are stale" : "Preview · monitor readings";
        if (sendingDisplay && sentFrame is { } sent)
        {
            layout = sent.Layout;
            var frame = sent.Frame;
            values = new(frame.DisplayTemperature, frame.FanRpm, frame.CpuLoad, frame.CpuMhz,
                frame.DisplayRingSegments, frame.DisplayBarSegments);
            state = $"Last sent {sent.Time:HH:mm:ss}" +
                (Stopwatch.GetElapsedTime(sent.Timestamp) >= DashboardReadings.StaleAfter ? " · stale" : "");
        }
        else if (sendingDisplay)
            state = "Waiting for the first USB frame…";
        else if (program?.Alternate is not null)
        {
            int remaining = program.IntervalSeconds - (int)Stopwatch.GetElapsedTime(previewStart).TotalSeconds % program.IntervalSeconds;
            state += $" · switches in {remaining}s";
        }

        InitialiseDisplayPanel();
        string unit = layout.Fahrenheit ? "°F" : "°C";
        string source = layout.Temperature switch
        {
            DisplayTemperature.Cpu => "CPU package",
            DisplayTemperature.GpuHotspot => "GPU hotspot",
            _ => "GPU edge"
        };
        panelSource!.Text = layout.Temperature == DisplayTemperature.Cpu ? "CPU" : "GPU";
        panelUnit!.Text = unit;
        string? ghz = values.Clock is int mhz ? ((mhz / 10) / 100d).ToString("0.00", CultureInfo.InvariantCulture) : null;
        panelTemperature!.Show(values.Temperature?.ToString(CultureInfo.InvariantCulture));
        panelRpm!.Show(values.Rpm?.ToString(CultureInfo.InvariantCulture));
        panelLoad!.Show(values.Load?.ToString(CultureInfo.InvariantCulture));
        panelClock!.Show(ghz);
        for (int index = 0; index < previewRing.Count; index++)
            previewRing[index].Stroke = index < values.Ring ? PanelAccent : PanelDim;
        for (int index = 0; index < previewBar.Count; index++)
        {
            previewBar[index].Visibility = layout.TemperatureBar ? Visibility.Visible : Visibility.Collapsed;
            previewBar[index].Stroke = index < values.Bar ? PanelWarm : PanelDim;
        }

        PreviewState.Text = state;
        PreviewLayout.Text = $"{source} · {layout.FanName} · {RingLabel(layout.Ring)}";
        PreviewReadings.Text = $"{Readout(values.Temperature, unit)} · {Readout(values.Rpm, "RPM")} · CPU " +
            $"{Readout(values.Load, "%")} · {ghz ?? "—"} GHz";
        AutomationProperties.SetName(DisplayPanel, $"Fixed-segment display. {PreviewLayout.Text}. {PreviewReadings.Text}.");

        static string Readout(int? value, string unit) => value is int reading ? $"{reading}{(unit == "%" ? "" : " ")}{unit}" : "Unavailable";
        static string RingLabel(DisplayRing ring) => ring switch
        {
            DisplayRing.CpuUsage => "CPU usage ring",
            DisplayRing.GpuUsage => "GPU usage ring",
            DisplayRing.Temperature => "Temperature ring",
            _ => "Ring off"
        };
    }

    private void InitialiseDisplayPanel()
    {
        if (panelTemperature is not null)
            return;

        double[] x = [120, 214, 214, 120, 26, 26, 120];
        double[] y = [8, 54, 176, 222, 176, 54, 8];
        var outline = new Polygon { Fill = new SolidColorBrush(Color.FromArgb(255, 27, 29, 38)) };
        for (int index = 0; index < 6; index++)
            outline.Points.Add(new(x[index], y[index]));
        DisplayPanel.Children.Add(outline);
        int[] counts = [3, 4, 3, 3, 4, 3];
        for (int edge = 0; edge < counts.Length; edge++)
        {
            for (int part = 0; part < counts[edge]; part++)
            {
                double start = (part + 0.08) / counts[edge];
                double end = (part + 0.92) / counts[edge];
                previewRing.Add(AddLine(
                    (x[edge] + (x[edge + 1] - x[edge]) * start - 120) * 0.93 + 120,
                    (y[edge] + (y[edge + 1] - y[edge]) * start - 115) * 0.93 + 115,
                    (x[edge] + (x[edge + 1] - x[edge]) * end - 120) * 0.93 + 120,
                    (y[edge] + (y[edge + 1] - y[edge]) * end - 115) * 0.93 + 115, 3.5, PanelDim));
            }
        }

        panelSource = Label("CPU", 54, 56);
        panelUnit = Label("°C", 175, 74);
        panelTemperature = new(DisplayPanel, 111, 50, 19, 37, 3);
        for (int i = 0; i < 10; i++)
            previewBar.Add(AddLine(96, 85 - i * 3.3, 103, 85 - i * 3.3, 1.8, PanelDim));
        AddLine(48, 99, 193, 99, 1, PanelDim);
        var loadOutline = new Polygon { Stroke = PanelDim, StrokeThickness = 1.5 };
        foreach (var point in new Windows.Foundation.Point[] { new(78, 109), new(112, 122), new(112, 161),
            new(78, 178), new(47, 161), new(47, 122) })
            loadOutline.Points.Add(point);
        DisplayPanel.Children.Add(loadOutline);
        panelLoad = new(DisplayPanel, 54, 123, 13, 25, 3);
        Label("%", 97, 135);
        Label("CPU", 70, 154);
        panelRpm = new(DisplayPanel, 130, 110, 12, 22, 4);
        Label("RPM", 151, 132);
        panelClock = new(DisplayPanel, 133, 150, 13, 23, 3);
        Label("GHz", 151, 174);
    }

    private Line AddLine(double x1, double y1, double x2, double y2, double thickness, Brush brush)
    {
        var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = brush, StrokeThickness = thickness };
        DisplayPanel.Children.Add(line);
        return line;
    }

    private TextBlock Label(string text, double x, double y)
    {
        var label = new TextBlock { Text = text, FontSize = 11, Foreground = PanelLabel };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        DisplayPanel.Children.Add(label);
        return label;
    }

    private sealed class PanelDigits
    {
        // Seven-segment masks in top, upper-right, lower-right, bottom, lower-left, upper-left, middle order.
        private static readonly int[] Masks = [63, 6, 91, 79, 102, 109, 125, 7, 127, 111];
        private readonly List<Line[]> digits = [];
        private readonly Ellipse decimalPoint;
        private readonly int startingX;
        private readonly int digitWidth;

        internal PanelDigits(Canvas panel, int x, int y, int width, int height, int count)
        {
            startingX = x;
            digitWidth = width;
            double mid = y + height / 2d, bottom = y + height;
            for (int digit = 0; digit < count; digit++, x += width + 2)
            {
                double left = x + 1, right = x + width - 2;
                digits.Add([
                    Segment(left + 2, y + 2, right - 2, y + 2),
                    Segment(right, y + 4, right, mid - 2),
                    Segment(right, mid + 2, right, bottom - 4),
                    Segment(left + 2, bottom - 2, right - 2, bottom - 2),
                    Segment(left, mid + 2, left, bottom - 4),
                    Segment(left, y + 4, left, mid - 2),
                    Segment(left + 2, mid, right - 2, mid)]);
            }

            decimalPoint = new Ellipse { Width = 2.5, Height = 2.5, Fill = PanelLit };
            Canvas.SetTop(decimalPoint, bottom - 3);
            panel.Children.Add(decimalPoint);

            Line Segment(double x1, double y1, double x2, double y2)
            {
                var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, StrokeThickness = 2,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                panel.Children.Add(line);
                return line;
            }
        }

        internal void Show(string? text)
        {
            string values = text?.Replace(".", "").PadLeft(digits.Count) ?? new string('-', digits.Count);
            for (int digit = 0; digit < digits.Count; digit++)
            {
                char value = values[digit];
                int mask = char.IsAsciiDigit(value) ? Masks[value - '0'] : value == '-' ? 64 : 0;
                for (int bit = 0; bit < 7; bit++)
                    digits[digit][bit].Stroke = (mask & (1 << bit)) != 0 ? PanelLit : PanelDim;
            }

            int dot = text?.IndexOf('.') ?? -1;
            decimalPoint.Visibility = dot < 0 ? Visibility.Collapsed : Visibility.Visible;
            if (dot >= 0)
                Canvas.SetLeft(decimalPoint, startingX + (digits.Count - values.TrimStart().Length + dot) * (digitWidth + 2) - 2);
        }
    }
}
