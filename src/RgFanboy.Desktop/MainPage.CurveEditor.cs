using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using RGfanboy.Discovery;
using Windows.Foundation;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private sealed record CurveRow(Grid Container, TextBox Temperature, TextBox Duty, Button Remove);
    private readonly List<CurveRow> curveRows = [];
    private FanCurve? previewCurve;
    private bool replacingCurve;
    private const double CurveInset = 11;
    private uint? curvePointerId;
    private int draggedPoint = -1;
    private int selectedPoint = -1;

    private async void StartCurveClicked(object sender, RoutedEventArgs args) => await StartCurve();

    private async Task StartCurve()
    {
        if (!HasMotherboardAccess)
        {
            ShowError("Administrator access required", "Open the administrator window to run the case fan curve.");
            return;
        }
        if (previewCurve is not FanCurve curve)
            return;
        await StartCoolingCurve(curve, null);
    }

    private async void OpenCurveClicked(object sender, RoutedEventArgs args)
    {
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(ownerId);
            picker.FileTypeFilter.Add(".json");
            var file = await picker.PickSingleFileAsync();
            if (file is null)
                return;
            FanCurve curve = await Task.Run(() => FanCurve.Load(file.Path));
            LoadCurve(curve);
            ErrorBar.IsOpen = false;
            OperationText.Text = $"Opened {Path.GetFileName(file.Path)}";
        }
        catch (Exception error)
        {
            ShowError("Could not open the fan curve", error.Message);
        }
    }

    private async void SaveCurveClicked(object sender, RoutedEventArgs args)
    {
        if (previewCurve is not FanCurve curve)
        {
            ShowError("Invalid fan curve", CurveState.Text);
            return;
        }

        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(ownerId)
            {
                SuggestedFileName = "ez-conn.curve",
                DefaultFileExtension = ".json",
                ShowOverwritePrompt = true
            };
            picker.FileTypeChoices.Add("JSON fan curve", [".json"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
                return;
            await File.WriteAllTextAsync(file.Path, curve.ToJson());
            ErrorBar.IsOpen = false;
            OperationText.Text = $"Saved {Path.GetFileName(file.Path)}";
        }
        catch (Exception error)
        {
            ShowError("Could not save the fan curve", error.Message);
        }
    }

    private void LoadCurve(FanCurve curve)
    {
        previewCurve = curve;
        if (CurveRows is null)
            return;
        replacingCurve = true;
        curveRows.Clear();
        CurveRows.Children.Clear();
        foreach (var point in curve.Points)
            AddCurveRow(curveRows.Count, point);
        replacingCurve = false;
        selectedPoint = -1;
        CurveChanged();
    }

    private void AddPointClicked(object sender, RoutedEventArgs args)
    {
        if (previewCurve is not { PointCount: < 16 } curve)
            return;
        var points = curve.Points;
        int index = points.Count;
        double temperature = Math.Min(100, points[^1].TemperatureC + 5);
        if (points[^1].TemperatureC >= 100)
        {
            index = Enumerable.Range(1, points.Count - 1)
                .MaxBy(i => points[i].TemperatureC - points[i - 1].TemperatureC);
            temperature = (points[index - 1].TemperatureC + points[index].TemperatureC) / 2;
            if (temperature <= points[index - 1].TemperatureC || temperature >= points[index].TemperatureC)
                return;
        }
        AddCurveRow(index, new(temperature, curve.Evaluate(temperature)));
        CurveChanged();
        curveRows[index].Temperature.Focus(FocusState.Programmatic);
    }

    private void AddCurveRow(int index, FanCurve.Point point)
    {
        var container = new Grid { ColumnSpacing = 8 };
        container.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        container.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        container.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var temperature = new TextBox { Text = point.TemperatureC.ToString(CultureInfo.CurrentCulture) };
        var duty = new TextBox { Text = point.DutyPercent.ToString(CultureInfo.CurrentCulture) };
        var remove = new Button { Content = new SymbolIcon(Symbol.Remove) };
        var row = new CurveRow(container, temperature, duty, remove);
        remove.Click += (_, _) =>
        {
            if (curveRows.Count <= 2)
                return;
            int removed = curveRows.IndexOf(row);
            curveRows.RemoveAt(removed);
            CurveRows.Children.Remove(container);
            CurveChanged();
            curveRows[Math.Min(removed, curveRows.Count - 1)].Temperature.Focus(FocusState.Programmatic);
        };
        temperature.GotFocus += (_, _) => SelectCurveRow(row);
        duty.GotFocus += (_, _) => SelectCurveRow(row);
        temperature.TextChanged += (_, _) => CurveChanged();
        duty.TextChanged += (_, _) => CurveChanged();
        Grid.SetColumn(duty, 1);
        Grid.SetColumn(remove, 2);
        container.Children.Add(temperature);
        container.Children.Add(duty);
        container.Children.Add(remove);
        curveRows.Insert(index, row);
        CurveRows.Children.Insert(index, container);
    }

    private void SelectCurveRow(CurveRow row)
    {
        selectedPoint = curveRows.IndexOf(row);
        DrawCurve();
    }

    private void CurveChanged()
    {
        if (replacingCurve)
            return;

        try
        {
            previewCurve = FanCurve.Create(curveRows.Select(ReadPoint));
            CurveState.Text = $"{previewCurve.PointCount} points · Start custom curve to run this draft.";
        }
        catch (InvalidDataException error)
        {
            previewCurve = null;
            CurveState.Text = error.Message;
        }
        DrawCurve();
        UpdateCurveControls(HasMotherboardAccess && CanStart(HardwareArea.Cooling));

        static FanCurve.Point ReadPoint(CurveRow row)
        {
            if (!double.TryParse(row.Temperature.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double temperature) ||
                !int.TryParse(row.Duty.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int duty))
                throw new InvalidDataException("Enter a temperature and a whole duty percentage for every point.");
            return new(temperature, duty);
        }
    }

    private void UpdateCurveControls(bool canStart)
    {
        CurveTools.IsEnabled = !closeWhenFinished;
        StartCurveButton.IsEnabled = canStart && previewCurve is not null;
        AddPointButton.IsEnabled = previewCurve is { PointCount: < 16 };
        for (int index = 0; index < curveRows.Count; index++)
        {
            var row = curveRows[index];
            row.Remove.IsEnabled = curveRows.Count > 2;
            AutomationProperties.SetName(row.Temperature, $"Point {index + 1} temperature in degrees Celsius");
            AutomationProperties.SetName(row.Duty, $"Point {index + 1} duty percentage");
            AutomationProperties.SetName(row.Remove, $"Remove curve point {index + 1}");
        }
    }

    private void CurveResized(object sender, SizeChangedEventArgs args) => DrawCurve();
    private void CurveThemeChanged(FrameworkElement sender, object args) => DrawCurve();

    private Point CurvePosition(FanCurve.Point point) => new(
        CurveInset + Math.Max(0, CurveSurface.ActualWidth - 2 * CurveInset) * point.TemperatureC / 100,
        CurveInset + Math.Max(0, CurveSurface.ActualHeight - 2 * CurveInset) * (1 - point.DutyPercent / 100d));

    private void DrawCurve()
    {
        if (CurveLine is null || CurveHandles is null)
            return;
        var line = new PointCollection();
        if (previewCurve is { } curve)
        {
            line.Add(CurvePosition(curve.Points[0] with { TemperatureC = 0 }));
            foreach (var point in curve.Points)
                line.Add(CurvePosition(point));
            line.Add(CurvePosition(curve.Points[^1] with { TemperatureC = 100 }));
        }
        CurveLine.Points = line;
        int count = Math.Max(0, line.Count - 2);
        while (CurveHandles.Children.Count > count)
            CurveHandles.Children.RemoveAt(CurveHandles.Children.Count - 1);
        for (int index = 0; index < count; index++)
        {
            if (index == CurveHandles.Children.Count)
                CurveHandles.Children.Add(new Ellipse());
            var handle = (Ellipse)CurveHandles.Children[index];
            double diameter = index == selectedPoint ? 14 : 10;
            handle.Width = handle.Height = diameter;
            handle.Fill = CurveLine.Stroke;
            Canvas.SetLeft(handle, line[index + 1].X - diameter / 2);
            Canvas.SetTop(handle, line[index + 1].Y - diameter / 2);
        }
    }

    private void CurvePressed(object sender, PointerRoutedEventArgs args)
    {
        if (closeWhenFinished || curvePointerId.HasValue || previewCurve is not { } curve)
            return;
        var pointer = args.GetCurrentPoint(CurveSurface);
        if (!pointer.Properties.IsLeftButtonPressed)
            return;
        int closest = -1;
        double distance = 15 * 15;
        for (int index = 0; index < curve.PointCount; index++)
        {
            Point point = CurvePosition(curve.Points[index]);
            double dx = point.X - pointer.Position.X, dy = point.Y - pointer.Position.Y;
            double candidate = dx * dx + dy * dy;
            if (candidate < distance)
            {
                closest = index;
                distance = candidate;
            }
        }
        if (closest < 0 || !CurveSurface.CapturePointer(args.Pointer))
            return;
        draggedPoint = selectedPoint = closest;
        curvePointerId = args.Pointer.PointerId;
        DrawCurve();
        args.Handled = true;
    }

    private void CurveMoved(object sender, PointerRoutedEventArgs args)
    {
        if (curvePointerId != args.Pointer.PointerId || previewCurve is not { } curve ||
            draggedPoint >= curveRows.Count || CurveSurface.ActualWidth <= 2 * CurveInset ||
            CurveSurface.ActualHeight <= 2 * CurveInset)
            return;
        Point position = args.GetCurrentPoint(CurveSurface).Position;
        double temperature = 100 * (position.X - CurveInset) / (CurveSurface.ActualWidth - 2 * CurveInset);
        double duty = 100 * (1 - (position.Y - CurveInset) / (CurveSurface.ActualHeight - 2 * CurveInset));
        if (CurvePointEdit.Drag(curve, draggedPoint, temperature, (int)Math.Round(duty)) is not { } point ||
            point == curve.Points[draggedPoint])
            return;
        var row = curveRows[draggedPoint];
        replacingCurve = true;
        row.Temperature.Text = point.TemperatureC.ToString(CultureInfo.CurrentCulture);
        row.Duty.Text = point.DutyPercent.ToString(CultureInfo.CurrentCulture);
        replacingCurve = false;
        CurveChanged();
        args.Handled = true;
    }

    private void CurvePointerEnded(object sender, PointerRoutedEventArgs args)
    {
        if (curvePointerId != args.Pointer.PointerId)
            return;
        curvePointerId = null;
        draggedPoint = -1;
        CurveSurface.ReleasePointerCapture(args.Pointer);
        args.Handled = true;
    }
}
