using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace RGfanboy_Desktop;

internal sealed class TelemetryGauge
{
    private const double FaceSize = 140;
    private const double Radius = 59;
    private readonly TextBlock reading = new()
    {
        Text = "—", FontSize = 34, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center
    };
    private readonly TextBlock caption = new() { Opacity = 0.74, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Path activeRing = new() { StrokeThickness = 11 };
    private readonly string label;
    private readonly double maximum;
    private (double? Value, bool Stale)? previous;

    internal TelemetryGauge(Border host, string label, double maximum, Path track)
    {
        this.label = label;
        this.maximum = maximum;

        // The XAML track supplies a live theme brush to both parts of the gauge.
        track.Data = new EllipseGeometry { Center = new Point(FaceSize / 2, FaceSize / 2), RadiusX = Radius, RadiusY = Radius };
        activeRing.SetBinding(Shape.StrokeProperty, new Microsoft.UI.Xaml.Data.Binding
        {
            Source = track,
            Path = new PropertyPath(nameof(Shape.Stroke))
        });
        var text = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(reading);
        text.Children.Add(caption);
        var face = new Grid { Width = FaceSize, Height = FaceSize };
        host.Child = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = face };
        face.Children.Add(track);
        face.Children.Add(activeRing);
        face.Children.Add(text);
        AutomationProperties.SetAccessibilityView(reading, AccessibilityView.Content);
        AutomationProperties.SetAccessibilityView(caption, AccessibilityView.Raw);
        Update(null, TimeSpan.Zero);
    }

    internal void Update(double? value, TimeSpan age)
    {
        bool stale = DashboardReadings.IsReading(value) && age >= DashboardReadings.StaleAfter;
        double? current = DashboardReadings.IsReading(value) && !stale ? value : null;
        if (previous == (current, stale))
            return;
        previous = (current, stale);
        reading.Text = current?.ToString("0.#") ?? "—";
        caption.Text = current.HasValue ? "°C" : stale ? "Stale" : "Unavailable";
        AutomationProperties.SetName(reading, $"{label} {DashboardReadings.Format(value, "°C", age)}");

        double fraction = Math.Clamp(current.GetValueOrDefault() / maximum, 0, 1);
        activeRing.Data = fraction switch
        {
            <= 0 => null,
            >= 1 => new EllipseGeometry { Center = new Point(FaceSize / 2, FaceSize / 2), RadiusX = Radius, RadiusY = Radius },
            _ => PartialRing(fraction)
        };
    }

    private static PathGeometry PartialRing(double fraction)
    {
        double centre = FaceSize / 2;
        double angle = fraction * 2 * Math.PI;
        var arc = new ArcSegment
        {
            Point = new(centre + Radius * Math.Sin(angle), centre - Radius * Math.Cos(angle)),
            Size = new(Radius, Radius),
            IsLargeArc = fraction > 0.5,
            SweepDirection = SweepDirection.Clockwise
        };
        var figure = new PathFigure { StartPoint = new(centre, centre - Radius), Segments = { arc } };
        return new PathGeometry { Figures = { figure } };
    }
}
