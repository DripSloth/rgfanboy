using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace RGfanboy_Desktop;

public sealed partial class TelemetryChart : UserControl
{
    internal readonly record struct Sample(TimeSpan Age, double? Primary, double? Secondary = null);

    internal static readonly TimeSpan Duration = TimeSpan.FromMinutes(1);
    private Sample[] samples = [];
    private double minimum;
    private double maximum = 1;
    private bool fill;

    public TelemetryChart() => InitializeComponent();

    public static readonly DependencyProperty PrimaryBrushProperty =
        DependencyProperty.Register(nameof(PrimaryBrush), typeof(Brush), typeof(TelemetryChart), new PropertyMetadata(null));

    public static readonly DependencyProperty SecondaryBrushProperty =
        DependencyProperty.Register(nameof(SecondaryBrush), typeof(Brush), typeof(TelemetryChart), new PropertyMetadata(null));

    public Brush? PrimaryBrush
    {
        get => (Brush?)GetValue(PrimaryBrushProperty);
        set => SetValue(PrimaryBrushProperty, value);
    }

    public Brush? SecondaryBrush
    {
        get => (Brush?)GetValue(SecondaryBrushProperty);
        set => SetValue(SecondaryBrushProperty, value);
    }

    internal void Update(Sample[] data, double lower, double upper, bool fillArea, string emptyMessage)
    {
        samples = data;
        minimum = lower;
        maximum = upper;
        fill = fillArea;
        TopTick.Text = $"{maximum:0}";
        MiddleTick.Text = $"{(maximum + minimum) / 2:0.#}";
        BottomTick.Text = $"{minimum:0}";
        EmptyMessage.Text = emptyMessage;
        Draw();
    }

    private void OnPlotSizeChanged(object sender, SizeChangedEventArgs e) => Draw();

    private void Draw()
    {
        double width = Plot.ActualWidth;
        double height = Plot.ActualHeight;
        if (width <= 2 || height <= 2)
            return;

        var area = new PathGeometry();
        PathGeometry primary = DrawSeries(false, area);
        PathGeometry secondary = DrawSeries(true, null);
        MainLine.Data = primary;
        SecondLine.Data = secondary;
        AreaFill.Data = area;
        EmptyMessage.Visibility = primary.Figures.Count + secondary.Figures.Count == 0
            ? Visibility.Visible : Visibility.Collapsed;

        PathGeometry DrawSeries(bool second, PathGeometry? areaGeometry)
        {
            var geometry = new PathGeometry();
            var points = new List<Point>();
            TimeSpan? previousAge = null;
            foreach (var sample in samples)
            {
                if (previousAge - sample.Age >= DashboardReadings.StaleAfter)
                    AddSeries();
                previousAge = sample.Age;

                double? reading = second ? sample.Secondary : sample.Primary;
                if (reading is not double value || !double.IsFinite(value))
                {
                    AddSeries();
                    continue;
                }

                double x = 1 + (width - 2) * (1 - sample.Age / Duration);
                double y = 1 + (height - 2) * (1 - (Math.Clamp(value, minimum, maximum) - minimum) / (maximum - minimum));
                points.Add(new Point(x, y));
            }
            AddSeries();
            return geometry;

            void AddSeries()
            {
                if (points.Count == 0)
                    return;

                var line = new PathFigure { StartPoint = points[0] };
                for (int i = 1; i < points.Count; i++)
                    line.Segments.Add(new LineSegment { Point = points[i] });
                if (points.Count == 1)
                {
                    Point point = points[0];
                    line.Segments.Add(new LineSegment { Point = new Point(point.X > width - 4 ? point.X - 3 : point.X + 3, point.Y) });
                }
                geometry.Figures.Add(line);

                if (fill && areaGeometry is not null && points.Count > 1)
                {
                    var areaFigure = new PathFigure { StartPoint = new Point(points[0].X, height - 1), IsClosed = true };
                    foreach (Point point in points)
                        areaFigure.Segments.Add(new LineSegment { Point = point });
                    areaFigure.Segments.Add(new LineSegment { Point = new Point(points[^1].X, height - 1) });
                    areaGeometry.Figures.Add(areaFigure);
                }
                points.Clear();
            }
        }
    }
}
