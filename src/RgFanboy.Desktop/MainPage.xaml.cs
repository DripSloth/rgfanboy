using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Principal;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RgFanboy.Discovery;
using Windows.Foundation;

namespace RgFanboy_Desktop;

public sealed partial class MainPage : Page
{
    private readonly bool elevated;
    private readonly List<MonitorSample> history = [];
    private readonly List<(NumberBox Temperature, NumberBox Duty, Button Remove)> curveRows = [];
    private CancellationTokenSource? activeOperation;
    private FanCurve? previewCurve;
    private OpenRgbDevice? rgbDevice;
    private AmdGpuSensors? gpu;
    private Exception? gpuStartupError;
    private WindowId ownerId;
    private bool closeWhenFinished;
    private string? operationName;
    private bool replacingCurve;
    private int metricColumns = 3;

    internal event Action? ReadyToClose;
    internal event Action? HideToTrayRequested;
    internal bool IsElevated => elevated;

    public MainPage()
    {
        InitializeComponent();
        using var identity = WindowsIdentity.GetCurrent();
        elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        Navigation.SelectedItem = MonitorNav;
        ElevationNotice.IsOpen = !elevated;
        CoolingTools.Visibility = elevated ? Visibility.Visible : Visibility.Collapsed;
        FanReadings.Visibility = elevated ? Visibility.Visible : Visibility.Collapsed;
        DirectDisplaySource.IsEnabled = elevated;
        UpdateColourPreview();
        UpdateControls();

        try
        {
            LoadCurve(FanCurve.Load(Path.Combine(AppContext.BaseDirectory, "ez-conn.curve.json")));
        }
        catch (Exception error)
        {
            ShowError("Example curve unavailable", error.Message);
        }

        Loaded += FirstRead;
    }

    internal void SetOwner(WindowId id) => ownerId = id;

    internal void SetTrayAvailability(bool available) =>
        HideToTrayButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;

    private void HideToTrayClicked(object sender, RoutedEventArgs args) => HideToTrayRequested?.Invoke();

    internal void ReleaseGpu()
    {
        try
        {
            gpu?.Dispose();
        }
        catch (InvalidOperationException error)
        {
            Trace.WriteLine(error.Message);
        }
    }

    private AmdGpuSensors OpenGpu()
    {
        if (gpuStartupError is not null)
            throw new InvalidOperationException("AMD ADLX telemetry is unavailable. Restart the app to try again.", gpuStartupError);
        try
        {
            // Reinitialising ADLX after termination crashes the tested installed driver.
            return gpu ??= AmdGpuSensors.Open(trackHistory: false);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            gpuStartupError = error;
            throw;
        }
    }

    internal bool RequestClose()
    {
        if (activeOperation is null)
            return true;

        closeWhenFinished = true;
        if (CanStop)
            RequestStop();
        else if (activeOperation.IsCancellationRequested == false)
            OperationText.Text = "Finishing the current request…";
        return false;
    }

    private async void FirstRead(object sender, RoutedEventArgs args)
    {
        Loaded -= FirstRead;
        if (!await TryStartProfile())
            await ReadMonitor(live: false);
    }

    private void OnNavigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item || MonitorView is null)
            return;
        MonitorView.Visibility = item.Tag as string == "monitor" ? Visibility.Visible : Visibility.Collapsed;
        CoolingView.Visibility = item.Tag as string == "cooling" ? Visibility.Visible : Visibility.Collapsed;
        LightingView.Visibility = item.Tag as string == "lighting" ? Visibility.Visible : Visibility.Collapsed;
        DisplayView.Visibility = item.Tag as string == "display" ? Visibility.Visible : Visibility.Collapsed;
        ProfilesView.Visibility = item.Tag as string == "profiles" ? Visibility.Visible : Visibility.Collapsed;
        if (ProfilesView.Visibility == Visibility.Visible)
            RefreshProfiles();
    }

    private async Task RunOperation(string name, Action<CancellationToken> work, string completed)
    {
        if (activeOperation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        activeOperation = cancellation;
        operationName = name;
        ErrorBar.IsOpen = false;
        OperationText.Text = name;
        UpdateControls();
        bool failed = false;
        try
        {
            await Task.Run(() => work(cancellation.Token));
            OperationText.Text = cancellation.IsCancellationRequested ? "Stopped" : completed;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            OperationText.Text = "Stopped";
        }
        catch (Exception error)
        {
            failed = true;
            OperationText.Text = "Operation ended";
            var message = error switch
            {
                SocketException => "Start the OpenRGB SDK server on 127.0.0.1:6742 and retry.",
                FileNotFoundException when name == "Sending display telemetry" =>
                    "Start HWiNFO Sensors and enable Shared Memory Support.",
                DllNotFoundException => "A required Windows hardware provider is unavailable.",
                _ => error.Message
            };
            ShowError(name, message);
        }
        finally
        {
            activeOperation = null;
            operationName = null;
            UpdateControls();
            if (closeWhenFinished)
            {
                closeWhenFinished = false;
                if (!failed)
                    ReadyToClose?.Invoke();
            }
        }
    }

    private void ShowError(string title, string message)
    {
        ErrorBar.Title = title;
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void Post(Action update) => DispatcherQueue.TryEnqueue(() => update());

    private void StopClicked(object sender, RoutedEventArgs args) => RequestStop();

    internal bool CanStop => activeOperation?.IsCancellationRequested == false &&
        operationName is "Monitoring every two seconds" or "Running fan curve" or "Holding fan boost" or "Sending display telemetry";

    internal void RequestStop()
    {
        if (!CanStop)
            return;
        OperationText.Text = operationName is "Running fan curve" or "Holding fan boost"
            ? "Stopping · waiting for BIOS duty restoration"
            : "Stopping…";
        activeOperation!.Cancel();
        UpdateControls();
    }

    private void UpdateControls()
    {
        bool ready = activeOperation is null;
        ReadNowButton.IsEnabled = ready;
        StartMonitorButton.IsEnabled = ready;
        ReadFansButton.IsEnabled = ready && elevated;
        BoostButton.IsEnabled = ready && elevated;
        DutyInput.IsEnabled = ready && elevated;
        SecondsInput.IsEnabled = ready && elevated;
        ElevateButton.IsEnabled = ready;
        CurveTools.IsEnabled = ready;
        StartCurveButton.IsEnabled = ready && elevated && previewCurve is not null;
        foreach (var row in curveRows)
        {
            row.Temperature.IsEnabled = ready;
            row.Duty.IsEnabled = ready;
            row.Remove.IsEnabled = ready && curveRows.Count > 2;
        }
        AddPointButton.IsEnabled = curveRows.Count < 16;
        ReadRgbButton.IsEnabled = ready;
        SetRgbButton.IsEnabled = ready && RgbOptions() is { Zone: { } zone } &&
            rgbDevice is { DirectMode: true } device &&
            device.Zones.Count(entry => entry.Name == zone) == 1 &&
            device.Zones.Any(entry => entry.Name == zone && entry.Index == Array.IndexOf(OpenRgbDevice.HeaderNames, zone) &&
                entry.Colours.Length > 0);
        ReadDisplayButton.IsEnabled = ready;
        StartDisplayButton.IsEnabled = ready && DisplaySource.SelectedIndex >= 0 &&
            (DisplaySource.SelectedIndex != 2 || elevated);
        StopButton.IsEnabled = CanStop;
        BusyProgress.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        UpdateProfileControls();
    }

    private async void ReadNowClicked(object sender, RoutedEventArgs args) => await ReadMonitor(live: false);

    private async void StartMonitorClicked(object sender, RoutedEventArgs args) => await ReadMonitor(live: true);

    private async Task ReadMonitor(bool live)
    {
        if (live)
        {
            history.Clear();
            DrawHistory();
        }

        await RunOperation(live ? "Monitoring every two seconds" : "Reading sensors",
            cancellation => DesktopMonitor.Run(live, elevated, OpenGpu, sample => Post(() => ShowSample(sample)), cancellation),
            live ? "Monitoring stopped" : "Sensors refreshed");
    }

    private void ShowSample(MonitorSample sample)
    {
        CpuValue.Text = Formatted(sample.CpuCelsius, "°C");
        GpuValue.Text = Formatted(sample.Gpu?.EdgeCelsius, "°C");
        HotspotValue.Text = $"Hotspot {Formatted(sample.Gpu?.HotspotCelsius, "°C")} · Fan {Formatted(sample.Gpu?.FanRpm, "RPM")}";
        CaseFanValue.Text = Formatted(sample.CaseRpm, "RPM");
        CpuFanValue.Text = "CPU fan " + Formatted(sample.CpuFanRpm, "RPM");
        string gpu = sample.GpuError ?? sample.Gpu?.Name ?? "GPU unavailable";
        MonitorSourceText.Text = $"{gpu} · {sample.BoardSource}";
        history.Add(sample);
        if (history.Count > 60)
            history.RemoveAt(0);
        SampleTime.Text = history.Count == 1 ? $"Sampled at {DateTime.Now:HH:mm:ss}"
            : $"{history.Count} samples · latest {DateTime.Now:HH:mm:ss}";
        DrawHistory();
    }

    private static string Formatted(double? value, string unit) =>
        value is double number && double.IsFinite(number) ? $"{number:0} {unit}" : "—";

    private void MetricGridResized(object sender, SizeChangedEventArgs args)
    {
        int columns = args.NewSize.Width >= 660 ? 3 : args.NewSize.Width >= 430 ? 2 : 1;
        if (columns == metricColumns)
            return;
        metricColumns = columns;
        MetricGrid.ColumnDefinitions.Clear();
        for (int index = 0; index < columns; index++)
            MetricGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        MetricGrid.RowDefinitions.Clear();
        for (int index = 0; index < (3 + columns - 1) / columns; index++)
            MetricGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(GpuCard, 1 % columns);
        Grid.SetRow(GpuCard, 1 / columns);
        Grid.SetColumn(FanCard, 2 % columns);
        Grid.SetRow(FanCard, 2 / columns);
    }

    private void TrendResized(object sender, SizeChangedEventArgs args) => DrawHistory();

    private void DrawHistory()
    {
        double width = TrendSurface.ActualWidth;
        double height = TrendSurface.ActualHeight;
        var values = history.SelectMany(sample => new[] { sample.CpuCelsius, sample.Gpu?.EdgeCelsius })
            .Where(value => value.HasValue && double.IsFinite(value.Value)).Select(value => value!.Value).ToArray();
        double minimum = values.Length == 0 ? 0 : Math.Max(0, Math.Floor((values.Min() - 5) / 10) * 10);
        double maximum = values.Length == 0 ? 100 : Math.Max(minimum + 20, Math.Ceiling((values.Max() + 5) / 10) * 10);
        TopTemperature.Text = $"{maximum:0} °C";
        MidTemperature.Text = $"{(maximum + minimum) / 2:0} °C";
        BottomTemperature.Text = $"{minimum:0} °C";
        CpuLine.Points = Plot(sample => sample.CpuCelsius);
        GpuLine.Points = Plot(sample => sample.Gpu?.EdgeCelsius);
        TrendEmpty.Visibility = CpuLine.Points.Count > 1 || GpuLine.Points.Count > 1
            ? Visibility.Collapsed : Visibility.Visible;

        PointCollection Plot(Func<MonitorSample, double?> select)
        {
            var points = new PointCollection();
            for (int index = 0; index < history.Count; index++)
            {
                if (select(history[index]) is double value && double.IsFinite(value))
                    points.Add(new Point(width * index / Math.Max(1, history.Count - 1),
                        height * (1 - (Math.Clamp(value, minimum, maximum) - minimum) / (maximum - minimum))));
                else
                    points.Clear();
            }
            return points;
        }
    }

    private async void ElevateClicked(object sender, RoutedEventArgs args)
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "RgFanboy.Desktop.exe");
        await RunOperation("Opening administrator window", _ =>
        {
            try
            {
                var launch = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
                launch.ArgumentList.Add("--load-startup-only");
                using var process = Process.Start(launch);
                if (process is null)
                    throw new InvalidOperationException("Windows did not open the administrator window.");
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException("Windows elevation was cancelled.");
            }
        }, "Administrator window opened");
    }

    private async void ReadFansClicked(object sender, RoutedEventArgs args)
    {
        await RunOperation("Reading EZ-Connect duty and RPM", _ =>
        {
            using var board = MotherboardFans.Open();
            string measurement = board.OpenEzConnect().Read().ToString();
            Post(() => FanReadings.Text = $"EZ-Connect · {measurement}");
        }, "Fan readings refreshed");
    }

    private async void BoostClicked(object sender, RoutedEventArgs args)
    {
        if (!IsWholeNumber(DutyInput.Value, 1, 100) || !IsWholeNumber(SecondsInput.Value, 3, 30))
        {
            ShowError("Invalid boost settings", "Enter an integer duty from 1–100% and a duration from 3–30 seconds.");
            return;
        }

        int duty = (int)DutyInput.Value;
        int seconds = (int)SecondsInput.Value;
        var results = new List<string>();
        await RunOperation("Holding fan boost", token =>
            FanCommands.Execute(null, duty, seconds, null, text =>
            {
                results.Add(text);
                string output = string.Join(Environment.NewLine, results);
                Post(() => FanReadings.Text = output);
            }, token),
            "Boost complete · BIOS duty restored");
    }

    private async void StartCurveClicked(object sender, RoutedEventArgs args) => await StartCurve();

    private async Task StartCurve()
    {
        if (!elevated)
        {
            ShowError("Administrator access required", "Open the administrator window to run the case fan curve.");
            return;
        }
        if (previewCurve is not FanCurve curve)
            return;
        await RunOperation("Running fan curve", token =>
            FanCommands.Execute(curve, null, 0, null, text => Post(() => FanReadings.Text = text), token),
            "Curve session ended");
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
        replacingCurve = true;
        curveRows.Clear();
        CurveRows.Children.Clear();
        foreach (var point in curve.Points)
            AddCurveRow(point.TemperatureC, point.DutyPercent);
        replacingCurve = false;
        CurveChanged();
    }

    private void AddPointClicked(object sender, RoutedEventArgs args)
    {
        if (curveRows.Count >= 16)
            return;
        var last = curveRows.LastOrDefault();
        double temperature = last.Temperature is not null && last.Temperature.Value < 100
            ? Math.Min(100, last.Temperature.Value + 5) : double.NaN;
        AddCurveRow(temperature, last.Duty?.Value ?? 100);
        CurveChanged();
        curveRows[^1].Temperature.Focus(FocusState.Programmatic);
    }

    private void AddCurveRow(double temperature, double duty)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(40) });
        var inputTemperature = new NumberBox { Minimum = 0, Maximum = 100, Value = temperature, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var inputDuty = new NumberBox { Minimum = 0, Maximum = 100, Value = duty, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var remove = new Button { Content = new SymbolIcon(Symbol.Remove), HorizontalAlignment = HorizontalAlignment.Stretch };
        remove.Click += (_, _) =>
        {
            curveRows.Remove((inputTemperature, inputDuty, remove));
            CurveRows.Children.Remove(row);
            CurveChanged();
        };
        inputTemperature.ValueChanged += (_, _) => CurveChanged();
        inputDuty.ValueChanged += (_, _) => CurveChanged();
        Grid.SetColumn(inputDuty, 1);
        Grid.SetColumn(remove, 2);
        row.Children.Add(inputTemperature);
        row.Children.Add(inputDuty);
        row.Children.Add(remove);
        curveRows.Add((inputTemperature, inputDuty, remove));
        CurveRows.Children.Add(row);
    }

    private void CurveChanged()
    {
        if (replacingCurve)
            return;

        for (int index = 0; index < curveRows.Count; index++)
        {
            var row = curveRows[index];
            AutomationProperties.SetName(row.Temperature, $"Point {index + 1} temperature in degrees Celsius");
            AutomationProperties.SetName(row.Duty, $"Point {index + 1} duty percentage");
            AutomationProperties.SetName(row.Remove, $"Remove curve point {index + 1}");
        }
        try
        {
            if (curveRows.Any(row => !IsWholeNumber(row.Duty.Value, 0, 100)))
                throw new InvalidDataException("Enter a whole duty percentage for every point.");
            previewCurve = FanCurve.Create(curveRows.Select(row => new FanCurve.Point(row.Temperature.Value, (int)row.Duty.Value)));
            CurveState.Text = $"{previewCurve.PointCount} points · 0–100 °C, 0–100% duty";
        }
        catch (InvalidDataException error)
        {
            previewCurve = null;
            CurveState.Text = error.Message;
        }

        DrawCurve();
        UpdateControls();
    }

    private static bool IsWholeNumber(double value, int min, int max) => value >= min && value <= max && value == Math.Truncate(value);

    private void CurveResized(object sender, SizeChangedEventArgs args) => DrawCurve();

    private void DrawCurve()
    {
        var points = new PointCollection();
        if (previewCurve is not null)
        {
            var width = CurveSurface.ActualWidth;
            var height = CurveSurface.ActualHeight;
            points.Add(new Point(0, height * (1 - previewCurve.Points[0].DutyPercent / 100d)));
            foreach (var point in previewCurve.Points)
                points.Add(new Point(width * point.TemperatureC / 100d, height * (1 - point.DutyPercent / 100d)));
            points.Add(new Point(width, height * (1 - previewCurve.Points[^1].DutyPercent / 100d)));
        }
        CurveLine.Points = points;
    }

    private string? SelectedZone => (ZonePicker.SelectedItem as ComboBoxItem)?.Tag as string;

    private RgbCommandOptions? RgbOptions() => SelectedZone is string zone
        ? RgbCommandOptions.Parse(["rgb", "set", zone, HexColour.Text.Trim()]) : null;

    private void HexChanged(object sender, TextChangedEventArgs args)
    {
        if (SetRgbButton is not null)
            UpdateColourPreview();
    }

    private void PickerChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        var colour = args.NewColor;
        HexColour.Text = $"{colour.R:X2}{colour.G:X2}{colour.B:X2}";
    }

    private void ZoneChanged(object sender, SelectionChangedEventArgs args)
    {
        if (SetRgbButton is null)
            return;
        ShowZone();
        UpdateColourPreview();
    }

    private void UpdateColourPreview()
    {
        if (RgbOptions() is { Colour: uint value })
            ColourPreview.Background = new SolidColorBrush(ColorHelper.FromArgb(255, (byte)value, (byte)(value >> 8), (byte)(value >> 16)));
        else
            ColourPreview.Background = null;
        UpdateControls();
    }

    private void ShowZone()
    {
        if (rgbDevice is null)
            return;
        var configured = rgbDevice.Zones.FirstOrDefault(zone => zone.Name == SelectedZone);
        RgbStatus.Text = configured is null
            ? "The selected header is unavailable in OpenRGB."
            : $"{configured.Name} · {configured.Colours.Length} configured LEDs · {(rgbDevice.DirectMode ? "Direct mode" : "Select Direct mode in OpenRGB")}";
    }

    private async void ReadRgbClicked(object sender, RoutedEventArgs args)
    {
        rgbDevice = null;
        RgbStatus.Text = "Reading controller…";
        await RunOperation("Reading OpenRGB", _ =>
        {
            using var sdk = OpenRgbClient.Connect();
            var board = sdk.FindMotherboard();
            Post(() =>
            {
                rgbDevice = board;
                ShowZone();
            });
        }, "OpenRGB controller read");
        if (rgbDevice is null)
            RgbStatus.Text = "Controller unavailable · check that OpenRGB is running and zone counts are configured.";
    }

    private async void SetRgbClicked(object sender, RoutedEventArgs args) => await ApplyColour();

    private async Task ApplyColour()
    {
        if (RgbOptions() is not { Zone: { } zone } options)
            return;
        await RunOperation("Applying header colour", _ =>
        {
            using var sdk = OpenRgbClient.Connect();
            var board = sdk.FindMotherboard();
            var target = board.GetWritableZone(zone);
            sdk.SetColour(board, target, options.Colour);
            Post(() => RgbStatus.Text = $"{zone} · {target.Colours.Length} LEDs · OpenRGB confirmed {options.ColourText}");
        }, "Colour applied");
    }

    private void DisplaySourceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (StartDisplayButton is not null)
            UpdateControls();
    }

    private async void ReadDisplayClicked(object sender, RoutedEventArgs args)
    {
        DisplayStatus.Text = "Checking the USB display…";
        await RunOperation("Checking Cooler Master display", _ =>
        {
            var info = WindowsAioDisplay.Inspect();
            Post(() => DisplayStatus.Text = $"2516:0234 · device version {info.Version:X4} · {info.OutputLength}-byte output report"
                + (info.SupportsWrites ? " · supported" : " · writes unavailable"));
        }, "USB display checked");
        if (ErrorBar.IsOpen)
            DisplayStatus.Text = "USB display unavailable";
    }

    private async void StartDisplayClicked(object sender, RoutedEventArgs args) => await StartDisplay();

    private async Task StartDisplay()
    {
        int source = DisplaySource.SelectedIndex;
        if (source is < 0 or > 2)
            return;
        if (source == 2 && !elevated)
        {
            ShowError("Administrator access required", "Open the administrator window to send direct CPU telemetry.");
            return;
        }
        await RunOperation("Sending display telemetry", token =>
            DisplayCommands.Stream(new(false, source == 0, source == 1, null),
                () => Post(() => DisplayStatus.Text = "Sending a frame about every two seconds"),
                frame => Post(() =>
                {
                    DisplayTemp.Text = $"{frame.Celsius} °C";
                    DisplayData.Text = DisplayCommands.FormatFrame(frame);
                }), token, source == 0 ? OpenGpu() : null),
            "Display telemetry stopped");
        DisplayStatus.Text = ErrorBar.IsOpen ? "Telemetry ended on error" : "Idle · the screen blanks after updates stop.";
    }
}
