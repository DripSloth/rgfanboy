using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace RGfanboy_Desktop;

public sealed partial class MainWindow : Window
{
    private readonly TrayIcon? tray;
    private readonly Process process = Process.GetCurrentProcess();
    private readonly DispatcherQueueTimer resourceTimer;
    private TimeSpan lastCpuTime;
    private long lastResourceSample;
    private bool quitting;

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
        AppTitleBar.Subtitle = $"v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}";
        AppWindow.Resize(new SizeInt32(1280, 936));
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        AppWindow.SetIcon(iconPath);
        Shell.SetOwner(AppWindow.Id);
        ApplyTheme(Shell.PreferredTheme);
        Shell.ThemeChanged += ApplyTheme;
        Shell.ReadyToClose += Close;
        AppWindow.Closing += (_, args) =>
        {
            if (!quitting && Shell.HasBackgroundOutput)
            {
                args.Cancel = true;
                if (tray?.IsRegistered == true)
                    HideToTray();
                else if (AppWindow.Presenter is OverlappedPresenter presenter)
                    presenter.Minimize();
            }
            else
                args.Cancel = !Shell.RequestClose();
        };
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
        tray = new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this), iconPath, () => Shell.CanStop, () => Shell.TrayQuitLabel,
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
        Shell.HideToTrayRequested += HideToTray;

        Closed += (_, _) =>
        {
            tray?.Dispose();
            resourceTimer.Stop();
            process.Dispose();
            Shell.ReleaseHardware();
        };
    }

    private void ApplyTheme(ElementTheme theme)
    {
        WindowLayout.RequestedTheme = theme;
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.PreferredTheme = theme switch
            {
                ElementTheme.Light => TitleBarTheme.Light,
                ElementTheme.Dark => TitleBarTheme.Dark,
                _ => TitleBarTheme.UseDefaultAppMode
            };
        }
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

    internal void HideToTray()
    {
        if (tray?.IsRegistered != true)
            return;
        AppWindow.Hide();
        UpdateWindowVisibility();
    }

    internal void ShowWindow()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } overlapped)
            overlapped.Restore();
        Activate();
        UpdateWindowVisibility();
    }

    private void ExitFromTray()
    {
        quitting = true;
        if (Shell.RequestClose())
            Close();
    }
}
