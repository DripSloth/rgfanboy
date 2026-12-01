using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace RgFanboy_Desktop;

public sealed partial class MainWindow : Window
{
    private readonly TrayIcon? tray;
    private readonly Process process = Process.GetCurrentProcess();
    private readonly DispatcherQueueTimer resourceTimer;
    private TimeSpan lastCpuTime;
    private long lastResourceSample;

    public MainWindow()
    {
        InitializeComponent();
        resourceTimer = DispatcherQueue.CreateTimer();
        resourceTimer.Interval = TimeSpan.FromSeconds(2);
        resourceTimer.Tick += (_, _) => UpdateResourceReadout();
        WindowLayout.SizeChanged += (_, args) =>
        {
            ResourceReadout.Visibility = args.NewSize.Width >= 540 ? Visibility.Visible : Visibility.Collapsed;
            UpdateWindowVisibility();
        };
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTitleBar.Subtitle = Shell.IsElevated ? "Administrator" : "v0.8.3";
        AppWindow.Resize(new SizeInt32(1280, 936));
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        AppWindow.SetIcon(iconPath);
        Shell.SetOwner(AppWindow.Id);
        Shell.ReadyToClose += Close;
        AppWindow.Closing += (_, args) => args.Cancel = !Shell.RequestClose();
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidVisibilityChange || args.DidPresenterChange)
                UpdateWindowVisibility();
        };
        Activated += (_, args) =>
        {
            UpdateWindowVisibility();
            if (args.WindowActivationState != WindowActivationState.Deactivated)
                Shell.RefreshDriverStatus();
        };
        if (!Shell.IsElevated)
        {
            tray = new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this), iconPath, () => Shell.CanStop,
                () => DispatcherQueue.TryEnqueue(ShowWindow),
                () => DispatcherQueue.TryEnqueue(Shell.RequestStop),
                () => DispatcherQueue.TryEnqueue(ExitFromTray),
                available => DispatcherQueue.TryEnqueue(() =>
                {
                    Shell.SetTrayAvailability(available);
                    if (!available && !AppWindow.IsVisible)
                        ShowWindow();
                }));
            Shell.SetTrayAvailability(tray.IsRegistered);
            Shell.HideToTrayRequested += () =>
            {
                if (tray.IsRegistered)
                {
                    AppWindow.Hide();
                    UpdateWindowVisibility();
                }
            };
        }

        Closed += (_, _) =>
        {
            tray?.Dispose();
            resourceTimer.Stop();
            process.Dispose();
            Shell.ReleaseHardware();
        };
    }

    private void UpdateWindowVisibility()
    {
        bool visible = AppWindow.IsVisible &&
            AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        Shell.SetWindowVisible(visible);
        bool showResources = visible && ResourceReadout.Visibility == Visibility.Visible;
        if (showResources == resourceTimer.IsRunning)
            return;
        if (showResources)
        {
            lastResourceSample = 0;
            UpdateResourceReadout();
            resourceTimer.Start();
        }
        else
            resourceTimer.Stop();
    }

    private void UpdateResourceReadout()
    {
        process.Refresh();
        var cpuTime = process.TotalProcessorTime;
        long now = Stopwatch.GetTimestamp();
        if (lastResourceSample != 0)
        {
            double interval = Stopwatch.GetElapsedTime(lastResourceSample, now).TotalSeconds;
            double cpu = (cpuTime - lastCpuTime).TotalSeconds / (interval * Environment.ProcessorCount) * 100;
            ProcessCpu.Text = $"CPU {Math.Clamp(cpu, 0, 100):F1}%";
        }
        ProcessMemory.Text = $"RAM {process.WorkingSet64 / (1024d * 1024):N0} MiB";
        lastCpuTime = cpuTime;
        lastResourceSample = now;
    }

    private void ShowWindow()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } overlapped)
            overlapped.Restore();
        Activate();
        UpdateWindowVisibility();
    }

    private void ExitFromTray()
    {
        if (Shell.RequestClose())
            Close();
        else
            ShowWindow();
    }
}
