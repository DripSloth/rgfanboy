using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RgFanboy.Discovery;
using Windows.Foundation;
using Windows.System;

namespace RgFanboy_Desktop;

public sealed partial class MainPage : Page
{
    private readonly bool elevated;
    private bool pawnIoInstalled;
    private readonly DesktopMonitor monitor;
    private readonly object gpuGate = new();
    private const int HistoryLimit = 60;
    private readonly object historyGate = new();
    private readonly List<MonitorSample> history = new(HistoryLimit);
    private readonly List<(NumberBox Temperature, NumberBox Duty, Button Remove)> curveRows = [];
    private MonitorSample[] chartSamples = [];
    private DateTime latestSampleTime;
    private int monitorRefreshPending;
    private volatile bool renderMonitor = true;
    private bool windowVisible = true;
    private enum HardwareArea { Cooling, CoolingRead, Lighting, Display, Elevation }
    private sealed record HardwareOperation(CancellationTokenSource Cancellation, string? StopMessage);
    private readonly Dictionary<HardwareArea, HardwareOperation> operations = [];
    private CancellationTokenSource? monitorCancellation;
    private bool liveMonitoring;
    private FanCurve? previewCurve;
    private bool lightingAvailable;
    private AmdGpuSensors? gpu;
    private Exception? gpuStartupError;
    private WindowId ownerId;
    private bool closeWhenFinished;
    private bool replacingCurve;
    private int metricColumns = 3;
    private string lightingHeader = "JAF";
    private string lightingColour = "408BFF";
    private ProfileDisplaySource displayPreference;

    internal event Action? ReadyToClose;
    internal event Action? HideToTrayRequested;
    internal bool IsElevated => elevated;
    private bool HasMotherboardAccess => elevated && pawnIoInstalled;

    public MainPage()
    {
        InitializeComponent();
        using var identity = WindowsIdentity.GetCurrent();
        elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        monitor = new(elevated);
        Navigation.SelectedItem = MonitorNav;
        RefreshDriverStatus();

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

    internal void SetWindowVisible(bool visible)
    {
        if (windowVisible == visible)
            return;
        windowVisible = visible;
        UpdateMonitorVisibility();
    }

    private void HideToTrayClicked(object sender, RoutedEventArgs args) => HideToTrayRequested?.Invoke();

    internal void RefreshDriverStatus()
    {
        pawnIoInstalled = MotherboardFans.PawnIoInstalled;
        UpdateControls();
    }

    internal void ReleaseHardware()
    {
        try
        {
            monitor.Dispose();
        }
        catch (InvalidOperationException error)
        {
            Trace.WriteLine(error.Message);
        }
        finally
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
    }

    private AmdGpuSensors OpenGpu()
    {
        lock (gpuGate)
            return OpenGpuCore();
    }

    private AmdGpuSensors OpenGpuCore()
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
        if (operations.Count == 0 && monitorCancellation is null)
            return true;

        closeWhenFinished = true;
        monitorCancellation?.Cancel();
        if (CanStop)
            RequestStop();
        else if (operations.Count != 0)
            OperationText.Text = "Finishing the current request…";
        UpdateControls();
        return false;
    }

    private void FinishClose()
    {
        if (closeWhenFinished && operations.Count == 0 && monitorCancellation is null)
        {
            closeWhenFinished = false;
            ReadyToClose?.Invoke();
        }
    }

    private async void FirstRead(object sender, RoutedEventArgs args)
    {
        Loaded -= FirstRead;
        _ = ReadMonitor(live: true);
        await TryStartProfile();
    }

    private void OnNavigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item || MonitorView is null)
            return;
        var tag = item.Tag as string;
        EnsureView(tag);
        ShowView(MonitorView, tag == "monitor");
        ShowView(CoolingView, tag == "cooling");
        ShowView(LightingView, tag == "lighting");
        ShowView(DisplayView, tag == "display");
        ShowView(ProfilesView, tag == "profiles");
        if (tag == "profiles")
            RefreshProfiles();
        UpdateMonitorVisibility();
        UpdateControls();
    }

    private void EnsureView(string? tag)
    {
        switch (tag)
        {
            case "cooling" when CoolingView is null:
                FindName(nameof(CoolingView));
                if (previewCurve is FanCurve curve)
                    LoadCurve(curve);
                break;
            case "lighting" when LightingView is null:
                FindName(nameof(LightingView));
                ApplyLightingSettings();
                break;
            case "display" when DisplayView is null:
                FindName(nameof(DisplayView));
                DisplaySource.SelectedIndex = displayPreference == ProfileDisplaySource.PawnIo ? 1 : 0;
                UpdateDisplaySourceInfo();
                break;
            case "profiles" when ProfilesView is null:
                FindName(nameof(ProfilesView));
                break;
        }
    }

    private static void ShowView(UIElement? view, bool selected)
    {
        if (view is not null)
            view.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void HomeFeatureClicked(object sender, RoutedEventArgs args)
    {
        var tag = (string)((AppBarButton)sender).Tag;
        SelectPage(tag);
        if (tag == "lighting" && !lightingAvailable)
            await ReadRgb();
        else if (tag == "display")
            await StartDisplay();
    }

    private bool CanStart(HardwareArea area) => !closeWhenFinished && !operations.ContainsKey(area);

    private bool CanStartDisplay(ProfileDisplaySource source) =>
        (source == ProfileDisplaySource.Gpu || HasMotherboardAccess) && CanStart(HardwareArea.Display);

    private async Task<bool> RunOperation(HardwareArea area, string name, Action<CancellationToken> work, string completed,
        string? stopMessage = null, Action<Exception>? reportError = null)
    {
        if (!CanStart(area))
            return false;

        using var cancellation = new CancellationTokenSource();
        operations.Add(area, new(cancellation, stopMessage));
        ErrorBar.IsOpen = false;
        OperationText.Text = name;
        UpdateControls();
        try
        {
            await Task.Run(() => work(cancellation.Token));
            OperationText.Text = cancellation.IsCancellationRequested ? "Hardware operation stopped" : completed;
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            OperationText.Text = "Hardware operation stopped";
            return true;
        }
        catch (Exception error)
        {
            closeWhenFinished = false;
            OperationText.Text = "Operation ended";
            var message = error switch
            {
                DllNotFoundException => "A required Windows hardware provider is unavailable.",
                _ => error.Message
            };
            if (reportError is not null)
                reportError(error);
            else
                ShowError(name, message);
            return false;
        }
        finally
        {
            operations.Remove(area);
            UpdateControls();
            FinishClose();
        }
    }

    private void ShowError(string title, string message)
    {
        ErrorBar.Title = title;
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void Post(Action update) => DispatcherQueue.TryEnqueue(() => update());

    private void StopCoolingClicked(object sender, RoutedEventArgs args) => Stop(HardwareArea.Cooling);
    private void StopDisplayClicked(object sender, RoutedEventArgs args) => Stop(HardwareArea.Display);

    private bool CanStopArea(HardwareArea area) =>
        operations.TryGetValue(area, out var operation) && CanStopOperation(operation);

    private static bool CanStopOperation(HardwareOperation operation) =>
        operation.StopMessage is not null && !operation.Cancellation.IsCancellationRequested;

    internal bool CanStop => operations.Values.Any(CanStopOperation);

    internal void RequestStop()
    {
        Stop(HardwareArea.Display);
        Stop(HardwareArea.Cooling);
    }

    private void Stop(HardwareArea area)
    {
        if (!operations.TryGetValue(area, out var operation) || !CanStopOperation(operation))
            return;
        OperationText.Text = operation.StopMessage;
        operation.Cancellation.Cancel();
        UpdateControls();
    }

    private void UpdateControls()
    {
        ReadNowButton.IsEnabled = monitorCancellation is null && !closeWhenFinished;
        StartMonitorButton.IsEnabled = !closeWhenFinished && (monitorCancellation is null ||
            (liveMonitoring && !monitorCancellation.IsCancellationRequested));
        StartMonitorButton.Label = liveMonitoring ? "Pause monitoring" : "Resume monitoring";
        string state = liveMonitoring
            ? monitorCancellation!.IsCancellationRequested ? "Monitoring pausing…" : "Monitoring live"
            : "Monitoring paused";
        MonitorState.Text = state;
        HomeDisplay.IsEnabled = CanStartDisplay(SelectedDisplaySource);
        UpdateAccessNotice(HomeAccessNotice, HomeAccessButton);
        if (BoostButton is not null)
        {
            bool idle = CanStart(HardwareArea.Cooling);
            bool canAccessBoard = HasMotherboardAccess && idle;
            UpdateAccessNotice(ElevationNotice, ElevateButton);
            CoolingTools.Visibility = HasMotherboardAccess ? Visibility.Visible : Visibility.Collapsed;
            FanReadings.Visibility = CoolingTools.Visibility;
            ReadFansButton.IsEnabled = HasMotherboardAccess && CanStart(HardwareArea.CoolingRead);
            BoostButton.IsEnabled = canAccessBoard;
            DutyInput.IsEnabled = canAccessBoard;
            SecondsInput.IsEnabled = canAccessBoard;
            CurveTools.IsEnabled = idle;
            StartCurveButton.IsEnabled = canAccessBoard && previewCurve is not null;
            foreach (var row in curveRows)
            {
                row.Temperature.IsEnabled = idle;
                row.Duty.IsEnabled = idle;
                row.Remove.IsEnabled = idle && curveRows.Count > 2;
            }
            AddPointButton.IsEnabled = curveRows.Count < 16;
        }
        if (TurnOffRgbButton is not null)
        {
            bool idle = CanStart(HardwareArea.Lighting);
            ReadRgbButton.IsEnabled = idle;
            ZonePicker.IsEnabled = idle;
            HexColour.IsEnabled = idle;
            SetRgbButton.IsEnabled = idle && lightingAvailable && RgbOptions() is not null;
            TurnOffRgbButton.IsEnabled = idle && lightingAvailable && SelectedZone is not null;
        }
        if (DisplayAccessButton is not null)
        {
            DisplaySource.IsEnabled = CanStart(HardwareArea.Display);
            ReadDisplayButton.IsEnabled = CanStart(HardwareArea.Display);
            StartDisplayButton.IsEnabled = CanStartDisplay(SelectedDisplaySource);
            DisplayAccessButton.Visibility = SelectedDisplaySource == ProfileDisplaySource.PawnIo && !HasMotherboardAccess
                ? Visibility.Visible : Visibility.Collapsed;
            DisplayAccessButton.Content = AccessAction;
            DisplayAccessButton.IsEnabled = CanStart(HardwareArea.Elevation);
            UpdateDisplaySourceInfo();
        }
        UpdateStopButton(StopCoolingButton, HardwareArea.Cooling);
        UpdateStopButton(StopDisplayButton, HardwareArea.Display);
        if (operations.GetValueOrDefault(HardwareArea.Cooling) is
            { StopMessage: string stoppingFans, Cancellation.IsCancellationRequested: true })
            OperationText.Text = stoppingFans;
        UpdateProfileControls();
    }

    private string AccessAction => pawnIoInstalled ? "Restart as administrator" : "Get signed PawnIO";

    private void UpdateAccessNotice(InfoBar notice, Button button)
    {
        notice.IsOpen = !HasMotherboardAccess;
        if (!notice.IsOpen)
            return;
        notice.Title = pawnIoInstalled ? "Full motherboard access" : "One-time driver setup";
        notice.Message = pawnIoInstalled
            ? "Restart RgFanboy as administrator to unlock fan control, CPU temperature and CPU display mode."
            : "Install the official signed PawnIO driver to unlock fan control and direct CPU readings.";
        button.Content = AccessAction;
        button.IsEnabled = CanStart(HardwareArea.Elevation);
    }

    private void UpdateStopButton(Button button, HardwareArea area)
    {
        button.IsEnabled = CanStopArea(area);
        button.Visibility = operations.GetValueOrDefault(area)?.StopMessage is null
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ReadNowClicked(object sender, RoutedEventArgs args) => await ReadMonitor(live: false);

    private async void StartMonitorClicked(object sender, RoutedEventArgs args)
    {
        if (liveMonitoring)
        {
            monitorCancellation!.Cancel();
            UpdateControls();
        }
        else
            await ReadMonitor(live: true);
    }

    private async Task ReadMonitor(bool live)
    {
        if (monitorCancellation is not null || closeWhenFinished)
            return;
        using var cancellation = new CancellationTokenSource();
        monitorCancellation = cancellation;
        liveMonitoring = live;
        UpdateControls();
        try
        {
            await Task.Run(() => monitor.Run(live, OpenGpu, RecordSample, cancellation.Token));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!closeWhenFinished)
                ShowError("Hardware monitoring paused", error.Message);
        }
        finally
        {
            monitorCancellation = null;
            liveMonitoring = false;
            UpdateControls();
            FinishClose();
        }
    }

    private void RecordSample(MonitorSample sample)
    {
        lock (historyGate)
        {
            if (history.Count == HistoryLimit)
                history.RemoveAt(0);
            history.Add(sample);
            latestSampleTime = DateTime.Now;
        }
        QueueMonitorRefresh();
    }

    private void UpdateMonitorVisibility()
    {
        renderMonitor = windowVisible && MonitorView.Visibility == Visibility.Visible;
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

        DateTime sampledAt;
        lock (historyGate)
        {
            if (history.Count == 0)
                return;
            chartSamples = history.ToArray();
            sampledAt = latestSampleTime;
        }

        MonitorSample sample = chartSamples[^1];
        CpuValue.Text = Formatted(sample.CpuCelsius, "°C");
        GpuValue.Text = Formatted(sample.Gpu?.EdgeCelsius, "°C");
        HotspotValue.Text = $"Hotspot {Formatted(sample.Gpu?.HotspotCelsius, "°C")} · Fan {Formatted(sample.Gpu?.FanRpm, "RPM")}";
        CaseFanValue.Text = Formatted(sample.CaseRpm, "RPM");
        CpuFanValue.Text = "CPU fan " + Formatted(sample.CpuFanRpm, "RPM");
        string gpu = sample.GpuError ?? sample.Gpu?.Name ?? "GPU unavailable";
        MonitorSourceText.Text = $"{gpu} · {sample.BoardSource}";
        SampleTime.Text = chartSamples.Length == 1 ? $"Sampled at {sampledAt:HH:mm:ss}"
            : $"{chartSamples.Length} samples · latest {sampledAt:HH:mm:ss}";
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
        if (!renderMonitor)
            return;
        double width = TrendSurface.ActualWidth;
        double height = TrendSurface.ActualHeight;
        double lowest = double.PositiveInfinity;
        double highest = double.NegativeInfinity;
        foreach (var sample in chartSamples)
        {
            Include(sample.CpuCelsius);
            Include(sample.Gpu?.EdgeCelsius);
        }
        double minimum = double.IsFinite(lowest) ? Math.Max(0, Math.Floor((lowest - 5) / 10) * 10) : 0;
        double maximum = double.IsFinite(highest) ? Math.Max(minimum + 20, Math.Ceiling((highest + 5) / 10) * 10) : 100;
        TopTemperature.Text = $"{maximum:0} °C";
        MidTemperature.Text = $"{(maximum + minimum) / 2:0} °C";
        BottomTemperature.Text = $"{minimum:0} °C";
        CpuLine.Points = Plot(sample => sample.CpuCelsius);
        GpuLine.Points = Plot(sample => sample.Gpu?.EdgeCelsius);
        TrendEmpty.Visibility = CpuLine.Points.Count > 1 || GpuLine.Points.Count > 1
            ? Visibility.Collapsed : Visibility.Visible;

        void Include(double? temperature)
        {
            if (temperature is double value && double.IsFinite(value))
            {
                lowest = Math.Min(lowest, value);
                highest = Math.Max(highest, value);
            }
        }

        PointCollection Plot(Func<MonitorSample, double?> select)
        {
            var points = new PointCollection();
            for (int index = 0; index < chartSamples.Length; index++)
            {
                if (select(chartSamples[index]) is double value && double.IsFinite(value))
                    points.Add(new Point(width * index / Math.Max(1, chartSamples.Length - 1),
                        height * (1 - (Math.Clamp(value, minimum, maximum) - minimum) / (maximum - minimum))));
                else
                    points.Clear();
            }
            return points;
        }
    }

    private async void ElevateClicked(object sender, RoutedEventArgs args)
    {
        if (!pawnIoInstalled)
        {
            if (!await Launcher.LaunchUriAsync(new Uri("https://pawnio.eu/")))
                ShowError("PawnIO setup", "Open pawnio.eu to get the official signed driver.");
            return;
        }
        if (elevated)
            return;

        string executable = Path.Combine(AppContext.BaseDirectory, "RgFanboy.Desktop.exe");
        bool launched = await RunOperation(HardwareArea.Elevation, "Restarting with motherboard access", _ =>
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
        if (launched && RequestClose())
            ReadyToClose?.Invoke();
    }

    private async void ReadFansClicked(object sender, RoutedEventArgs args)
    {
        await RunOperation(HardwareArea.CoolingRead, "Reading EZ-Connect duty and RPM", _ =>
        {
            string measurement = monitor.OpenBoard().OpenEzConnect().Read().ToString();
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
        await RunOperation(HardwareArea.Cooling, "Holding fan boost", token =>
            FanCommands.Execute(null, duty, seconds, null, text =>
            {
                results.Add(text);
                string output = string.Join(Environment.NewLine, results);
                Post(() => FanReadings.Text = output);
            }, token, monitor.OpenBoard),
            "Boost complete · BIOS duty restored", "Stopping boost · restoring BIOS control");
    }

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
        await RunOperation(HardwareArea.Cooling, "Running fan curve", token =>
            FanCommands.Execute(curve, null, 0, null, text => Post(() => FanReadings.Text = text), token, monitor.OpenBoard),
            "Curve session ended", "Stopping curve · restoring BIOS control");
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

    private string? SelectedZone => ZonePicker is null ? lightingHeader : (ZonePicker.SelectedItem as ComboBoxItem)?.Tag as string;

    private RgbCommandOptions? RgbOptions() => SelectedZone is string zone
        ? RgbCommandOptions.Parse(["rgb", "set", zone, HexColour?.Text.Trim() ?? lightingColour]) : null;

    private void ApplyLightingSettings()
    {
        ZonePicker.SelectedItem = ZonePicker.Items.OfType<ComboBoxItem>().First(item => item.Tag as string == lightingHeader);
        HexColour.Text = lightingColour;
        UpdateColourPreview();
    }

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

    private void ReportRgbError(Exception error)
    {
        lightingAvailable = false;
        OperationText.Text = "Lighting needs attention";
        RgbStatus.Text = "";
        RgbConnection.Title = "MSI lighting unavailable";
        RgbConnection.Message = error.Message;
        RgbConnection.IsOpen = true;
    }

    private async void ReadRgbClicked(object sender, RoutedEventArgs args) => await ReadRgb();

    private async Task ReadRgb()
    {
        if (!CanStart(HardwareArea.Lighting))
            return;
        lightingAvailable = false;
        RgbConnection.IsOpen = false;
        RgbStatus.Text = "Checking the MSI lighting controller…";
        HidCollection? detected = null;
        await RunOperation(HardwareArea.Lighting, "Checking motherboard lighting", _ => detected = WindowsMsiLighting.Inspect(),
            "MSI lighting controller ready", reportError: ReportRgbError);
        if (detected is null)
            return;

        lightingAvailable = true;
        RgbStatus.Text = $"MSI Mystic Light · USB HID · revision {detected.Version:X4}";
        UpdateControls();
    }

    private async void SetRgbClicked(object sender, RoutedEventArgs args) => await ApplyColour();

    private async void TurnOffRgbClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedZone is string zone)
            await ApplyColour(new RgbCommandOptions(zone, 0));
    }

    private async Task ApplyColour()
    {
        if (RgbOptions() is { } options)
            await ApplyColour(options);
    }

    private async Task ApplyColour(RgbCommandOptions options)
    {
        if (options.Zone is not string zone || !CanStart(HardwareArea.Lighting))
            return;
        RgbConnection.IsOpen = false;
        string result = options.Colour == 0 ? $"{zone} turned off" : $"{zone} set to {options.ColourText}";
        bool applied = await RunOperation(HardwareArea.Lighting, "Updating motherboard lighting",
            _ => WindowsMsiLighting.SetColour(zone, options.Colour), result, reportError: ReportRgbError);
        if (applied)
        {
            lightingAvailable = true;
            if (options.Colour == 0 && SelectedZone == zone)
                HexColour.Text = "000000";
            RgbStatus.Text = result;
            UpdateControls();
        }
    }

    private void DisplaySourceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (DisplaySourceInfo is not null)
        {
            UpdateDisplaySourceInfo();
            UpdateControls();
        }
    }

    private ProfileDisplaySource SelectedDisplaySource => DisplaySource is null ? displayPreference :
        DisplaySource.SelectedIndex == 1 ? ProfileDisplaySource.PawnIo : ProfileDisplaySource.Gpu;

    private void UpdateDisplaySourceInfo()
    {
        DisplaySourceInfo.Text = SelectedDisplaySource switch
        {
            ProfileDisplaySource.Gpu => "Uses Radeon edge temperature and GPU fan RPM. The load bar and clock show CPU activity.",
            ProfileDisplaySource.PawnIo when !pawnIoInstalled => "Install the signed PawnIO driver for CPU package temperature and CPU fan RPM.",
            ProfileDisplaySource.PawnIo when !elevated => "Restart as administrator to show CPU package temperature and CPU fan RPM.",
            ProfileDisplaySource.PawnIo => "Reads CPU package temperature and CPU fan RPM directly from the motherboard.",
            _ => "Choose which temperature and fan speed to send."
        };
    }

    private async void ReadDisplayClicked(object sender, RoutedEventArgs args)
    {
        DisplayStatus.Text = "Checking the USB display…";
        bool checkedDisplay = await RunOperation(HardwareArea.Display, "Checking Cooler Master display", _ =>
        {
            var info = WindowsAioDisplay.Inspect();
            Post(() => DisplayStatus.Text = $"2516:0234 · device version {info.Version:X4} · {info.OutputLength}-byte output report"
                + (info.SupportsWrites ? " · supported" : " · writes unavailable"));
        }, "USB display checked");
        if (!checkedDisplay)
            DisplayStatus.Text = "USB display unavailable";
    }

    private async void StartDisplayClicked(object sender, RoutedEventArgs args) => await StartDisplay();

    private async Task StartDisplay()
    {
        var source = SelectedDisplaySource;
        if (!CanStartDisplay(source))
            return;
        bool useGpu = source == ProfileDisplaySource.Gpu;
        bool streamed = await RunOperation(HardwareArea.Display, "Sending display telemetry", token =>
            DisplayCommands.Stream(new(false, useGpu, false, null),
                () => Post(() => DisplayStatus.Text = "Sending a frame about every two seconds"),
                frame => Post(() =>
                {
                    DisplayTemp.Text = $"{frame.Celsius} °C";
                    DisplayData.Text = DisplayCommands.FormatFrame(frame);
                }), token, useGpu ? OpenGpu() : null, monitor.OpenBoard),
            "Display telemetry stopped", "Stopping display updates…");
        DisplayStatus.Text = streamed ? "Idle · the screen blanks after updates stop." : "Telemetry ended on error";
    }
}
