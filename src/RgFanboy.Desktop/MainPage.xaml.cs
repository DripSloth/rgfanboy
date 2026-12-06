using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RGfanboy.Discovery;
using Windows.System;

namespace RGfanboy_Desktop;

public sealed partial class MainPage : Page
{
    private readonly bool elevated;
    private bool pawnIoInstalled;
    private readonly DesktopMonitor monitor;
    private readonly object gpuGate = new();
    private bool windowVisible = true;
    private enum HardwareArea { Cooling, Lighting, Display }
    private sealed record HardwareOperation(CancellationTokenSource Cancellation, string? StopMessage);
    private readonly Dictionary<HardwareArea, HardwareOperation> operations = [];
    private CancellationTokenSource? monitorCancellation;
    private bool liveMonitoring;
    private bool lightingAvailable;
    private AmdGpuSensors? gpu;
    private Exception? gpuStartupError;
    private WindowId ownerId;
    private bool closeWhenFinished;
    private string lightingHeader = "JAF";
    private string lightingColour = "408BFF";
    private ProfileDisplaySource displayPreference;

    internal event Action? ReadyToClose;
    internal event Action? HideToTrayRequested;
    private bool HasMotherboardAccess => elevated && pawnIoInstalled;

    public MainPage()
    {
        InitializeComponent();
        SetNavigationInset(Navigation.DisplayMode);
        readoutTimer = DispatcherQueue.CreateTimer();
        readoutTimer.Interval = TimeSpan.FromSeconds(1);
        readoutTimer.Tick += (_, _) => RefreshMonitor();
        using var identity = WindowsIdentity.GetCurrent();
        elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        monitor = new(elevated);
        Navigation.SelectedItem = MonitorNav;
        RefreshDriverStatus();
        UpdateMonitorVisibility();

        try
        {
            LoadCurve(FanCurve.Load(Path.Combine(AppContext.BaseDirectory, "ez-conn.curve.json")));
        }
        catch (Exception error)
        {
            ShowError("Example curve unavailable", error.Message);
        }

        LoadAppearance();
        Loaded += FirstRead;
    }

    internal void SetOwner(WindowId id) => ownerId = id;

    internal void SetTrayAvailability(bool available)
    {
        HideToTrayButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        UpdateFooterActions();
    }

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
        readoutTimer.Stop();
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
            finally
            {
                serviceLease?.Dispose();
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
        if (CanClose)
            return true;

        closeWhenFinished = true;
        serviceStartup?.Cancel();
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
        if (closeWhenFinished && CanClose)
        {
            closeWhenFinished = false;
            ReadyToClose?.Invoke();
        }
    }

    private bool CanClose => operations.Count == 0 && monitorCancellation is null && !lightingPumpRunning &&
        !signInUpdating && !serviceUpdating && serviceStartup is null;

    private async void FirstRead(object sender, RoutedEventArgs args)
    {
        Loaded -= FirstRead;
        await StartHardware();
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
        if (tag == "lighting" && !lightingChecked)
            _ = ReadRgb();
        UpdateMonitorVisibility();
        UpdateControls();
    }

    private void NavigationModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args) =>
        SetNavigationInset(args.DisplayMode);

    private void SetNavigationInset(NavigationViewDisplayMode mode)
    {
        if (PageViews is not null)
            PageViews.Margin = new Thickness(0, mode == NavigationViewDisplayMode.Minimal ? 42 : 0, 0, 0);
    }

    private void EnsureView(string? tag)
    {
        switch (tag)
        {
            case "cooling" when CoolingView is null:
                FindName(nameof(CoolingView));
                if (previewCurve is FanCurve curve)
                    LoadCurve(curve);
                UpdateCoolingControls();
                break;
            case "lighting" when LightingView is null:
                FindName(nameof(LightingView));
                InitialiseLighting();
                break;
            case "display" when DisplayView is null:
                FindName(nameof(DisplayView));
                if (loadedProfileId is null && preferences.Display is { } rememberedDisplay)
                    LoadRememberedDisplay(rememberedDisplay);
                else
                    LoadDisplayPreference();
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

    private void HomeFeatureClicked(object sender, RoutedEventArgs args) =>
        SelectPage((string)((FrameworkElement)sender).Tag);

    private async void HomeStartDisplayClicked(object sender, RoutedEventArgs args)
    {
        SelectPage("display");
        await StartDisplay();
    }

    private bool CanStart(HardwareArea area) => HardwareReady && !operations.ContainsKey(area);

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
            if (area != HardwareArea.Lighting)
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

    private void StopCoolingClicked(object sender, RoutedEventArgs args) => StopCooling();
    private void StopLightingClicked(object sender, RoutedEventArgs args) => StopLightingEffects();
    private void StopDisplayClicked(object sender, RoutedEventArgs args) => StopDisplay();

    private bool CanStopArea(HardwareArea area) =>
        operations.TryGetValue(area, out var operation) && CanStopOperation(operation);

    private static bool CanStopOperation(HardwareOperation operation) =>
        operation.StopMessage is not null && !operation.Cancellation.IsCancellationRequested;

    internal bool CanStop => lightingPlayback.HasSoftwareEffects || operations.Values.Any(CanStopOperation);
    internal bool HasBackgroundOutput => CanStop && serviceLease is null;
    internal string TrayQuitLabel => serviceLease is null ? "&Quit and stop live output" : "&Quit desktop";

    internal void RequestStop()
    {
        StopDisplay();
        StopLightingEffects();
        StopCooling();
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
        ReadNowButton.IsEnabled = CanReadMonitor();
        StartMonitorButton.IsEnabled = HardwareReady && (monitorCancellation is null ||
            (liveMonitoring && !monitorCancellation.IsCancellationRequested));
        StartMonitorButton.Label = liveMonitoring ? "Pause monitoring" : "Resume monitoring";
        string state = liveMonitoring
            ? monitorCancellation!.IsCancellationRequested ? "Monitoring pausing…" : "Monitoring live"
            : "Monitoring paused";
        MonitorState.Text = state;
        TrendEmpty.Text = liveMonitoring ? "Waiting for temperature samples…" : "Start live monitoring to plot sensor history.";
        RefreshHomeOutputs();
        HomeDisplay.IsEnabled = CanStartDesktopDisplay();
        UpdateDriverNotice(HomeAccessNotice);
        if (BoostButton is not null)
        {
            bool idle = CanStart(HardwareArea.Cooling);
            bool canAccessBoard = HasMotherboardAccess && idle;
            UpdateDriverNotice(CoolingDriverNotice);
            UpdateCoolingControls();
            BoostButton.IsEnabled = canAccessBoard;
            DutyInput.IsEnabled = canAccessBoard;
            SecondsInput.IsEnabled = canAccessBoard;
            UpdateCurveControls(canAccessBoard);
        }
        UpdateLightingControls();
        UpdateDisplayControls();
        StopLightingButton.Visibility = lightingPlayback.HasSoftwareEffects ? Visibility.Visible : Visibility.Collapsed;
        UpdateStopButton(StopCoolingButton, HardwareArea.Cooling);
        UpdateStopButton(StopDisplayButton, HardwareArea.Display);
        UpdateFooterActions();
        if (operations.GetValueOrDefault(HardwareArea.Cooling) is
            { StopMessage: string stoppingFans, Cancellation.IsCancellationRequested: true })
            OperationText.Text = stoppingFans;
        UpdateProfileControls();
    }

    private void UpdateDriverNotice(InfoBar notice)
    {
        notice.IsOpen = !pawnIoInstalled;
        if (!notice.IsOpen)
            return;
        notice.Title = "One-time driver setup";
        notice.Message = "Install the official signed PawnIO driver for fan control and direct CPU readings.";
    }

    private void UpdateStopButton(AppBarButton button, HardwareArea area)
    {
        button.IsEnabled = CanStopArea(area);
        button.Visibility = operations.GetValueOrDefault(area)?.StopMessage is null
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateFooterActions() => FooterActions.Visibility = FooterActions.PrimaryCommands
        .OfType<AppBarButton>().Any(button => button.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;

    private void FooterLayoutResized(object sender, SizeChangedEventArgs args)
    {
        if (FooterActions is null)
            return;
        bool narrow = args.NewSize.Width < 700;
        Grid.SetColumn(FooterActions, narrow ? 0 : 1);
        Grid.SetColumnSpan(FooterActions, narrow ? 2 : 1);
        Grid.SetRow(FooterActions, narrow ? 1 : 0);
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
        if (!CanReadMonitor())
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

    private async void GetPawnIoClicked(object sender, RoutedEventArgs args)
    {
        if (!await Launcher.LaunchUriAsync(new Uri("https://pawnio.eu/")))
            ShowError("PawnIO setup", "Open pawnio.eu to get the official signed driver.");
    }

    private static bool IsWholeNumber(double value, int min, int max) => value >= min && value <= max && value == Math.Truncate(value);

}
