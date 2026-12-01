using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace RgFanboy_Desktop;

public sealed partial class MainWindow : Window
{
    private readonly TrayIcon? tray;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTitleBar.Subtitle = Shell.IsElevated ? "Administrator" : "v0.7 preview";
        AppWindow.Resize(new SizeInt32(1280, 936));
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        AppWindow.SetIcon(iconPath);
        Shell.SetOwner(AppWindow.Id);
        Shell.ReadyToClose += Close;
        AppWindow.Closing += (_, args) => args.Cancel = !Shell.RequestClose();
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
                    AppWindow.Hide();
            };
        }

        Closed += (_, _) =>
        {
            tray?.Dispose();
            Shell.ReleaseGpu();
        };
    }

    private void ShowWindow()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } overlapped)
            overlapped.Restore();
        Activate();
    }

    private void ExitFromTray()
    {
        if (Shell.RequestClose())
            Close();
        else
            ShowWindow();
    }
}
